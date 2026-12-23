using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace TopIsland.Services;

/// <summary>
/// Прячет стандартные всплывающие уведомления Windows, пока их показывает остров.
/// Окно тоста (Windows.UI.Core.CoreWindow «Новое уведомление») не попадает в EnumWindows,
/// поэтому ищем его через WindowFromPoint в зоне тостов (правый нижний угол над панелью задач),
/// мгновенно скрываем и затем снимаем через UI Automation (кнопка DismissButton), чтобы тост не висел.
///
/// Оптимизация: в покое поток почти спит и делает лишь редкий страховочный скан (раз в ~0,9 с).
/// Когда приходит уведомление, NotificationService вызывает Pulse() — на несколько секунд
/// включается частый скан (35 мс), который ловит тост, как только тот появится.
/// </summary>
public sealed class ToastSuppressor : IDisposable
{
    private const int SW_HIDE = 0;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int StackStep = 208; // шаг между стопкой тостов, px
    private const int IdleScanMs = 900;
    private const int PulseScanMs = 35;
    private const int PulseDurationMs = 4500;

    private readonly Func<bool> _shouldSuppress;
    private Thread? _thread;
    private volatile bool _running;
    private readonly List<PendingDismiss> _pending = new();
    private readonly HashSet<IntPtr> _pendingSet = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly List<MonitorRects> _monitors = new();
    private long _pulseUntilTicks;
    private long _lastScanAt;
    private long _lastDismissAt;
    private long _monitorsAt;
    private int _errors;
    private int _lastErrorsLogged;

    public int SuppressedCount { get; private set; }

    private sealed class PendingDismiss
    {
        public IntPtr Hwnd;
        public DateTime StartedUtc;
    }

    private static readonly HashSet<string> ToastTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Новое уведомление", "New notification",
        "Нове сповіщення", "Новае апавяшчэнне", "Жаңа хабарлама",
        "Neue Benachrichtigung", "Nouvelle notification", "Nueva notificación", "Nuova notifica",
        "Nieuwe melding", "Nowe powiadomienie", "Nova notificação", "Nova notificação",
        "Yeni bildirim", "Ny meddelelse", "Nytt meddelande", "Ny ilmoitus", "Ny melding",
        "Nová oznámení", "Nové oznámenie", "Új értesítés", "Ειδοποίηση", "新着通知", "새 알림",
    };

    private static readonly HashSet<string> IgnoredTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "Интерфейс ввода Windows", "Windows Input Experience", "Настройки", "Settings", "Nahimic",
    };

    // Точки внутри карточки тоста: смещение влево от правого края монитора и вверх от низа рабочей области.
    private static readonly (int Dx, int Dy)[] ProbePoints =
    {
        (60, 60), (150, 100), (260, 80), (360, 130), (480, 90),
        (100, 180), (220, 160), (420, 60), (560, 120), (300, 40),
    };

    public ToastSuppressor(Func<bool> shouldSuppress)
    {
        _shouldSuppress = shouldSuppress;
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "TopIsland.ToastSuppressor" };
        try { _thread.SetApartmentState(ApartmentState.STA); } catch { }
        _thread.Start();
    }

    /// <summary>Будит подавитель на несколько секунд: пришло уведомление, стандартный тост может появиться прямо сейчас.</summary>
    public void Pulse()
    {
        long until = Environment.TickCount64 + PulseDurationMs;
        while (true)
        {
            long cur = Interlocked.Read(ref _pulseUntilTicks);
            if (until <= cur) break;
            if (Interlocked.CompareExchange(ref _pulseUntilTicks, until, cur) == cur) break;
        }
        try { _wake.Set(); } catch { }
    }

    private void Loop()
    {
        while (_running)
        {
            try
            {
                long now = Environment.TickCount64;
                bool pulse = now < Interlocked.Read(ref _pulseUntilTicks);
                bool suppress = _shouldSuppress();
                if (suppress && (pulse || now - _lastScanAt >= IdleScanMs))
                {
                    if (_monitors.Count == 0 || now - _monitorsAt >= (pulse ? 1500 : 15000))
                    {
                        _monitors.Clear();
                        _monitors.AddRange(GetMonitors());
                        _monitorsAt = now;
                    }
                    Scan();
                    _lastScanAt = Environment.TickCount64;
                }
                if (_pending.Count > 0 && now - _lastDismissAt >= (pulse ? 60 : 110))
                {
                    ProcessPending();
                    _lastDismissAt = Environment.TickCount64;
                }
                int wait = pulse ? PulseScanMs : (_pending.Count > 0 ? 90 : 250);
                _wake.WaitOne(wait);
            }
            catch (Exception ex)
            {
                _errors++;
                if (_lastErrorsLogged < 3)
                {
                    _lastErrorsLogged++;
                    Log.Error("Подавление стандартных уведомлений", ex);
                }
                try { Thread.Sleep(250); } catch { }
            }
        }
    }

    private void Scan()
    {
        foreach (var m in _monitors)
        {
            int right = m.Work.Right;
            int bottom = m.Work.Bottom;
            for (int level = 0; level < 4; level++)
            {
                int shift = level * StackStep;
                foreach (var (dx, dy) in ProbePoints)
                {
                    int y = bottom - dy - shift;
                    if (y <= m.Monitor.Top + 40) break;
                    var pt = new POINT { X = right - dx, Y = y };
                    IntPtr hwnd = WindowFromPoint(pt);
                    if (hwnd == IntPtr.Zero || _pendingSet.Contains(hwnd)) continue;
                    if (!IsToastWindow(hwnd)) continue;

                    // Мгновенно скрываем окно тоста, чтобы он не мелькал в обычном месте.
                    ShowWindow(hwnd, SW_HIDE);
                    EnqueueDismiss(hwnd);
                    SuppressedCount++;
                    if (SuppressedCount <= 5 || SuppressedCount % 25 == 0)
                        Log.Info($"Стандартное уведомление скрыто (всего {SuppressedCount}), показываем в острове");
                }
            }
        }
    }

    private static bool IsToastWindow(IntPtr hwnd)
    {
        try
        {
            if (!IsWindowVisible(hwnd)) return false;
            var cls = new StringBuilder(64);
            if (GetClassName(hwnd, cls, cls.Capacity) == 0 || cls.ToString() != "Windows.UI.Core.CoreWindow") return false;

            if (!GetWindowRect(hwnd, out var r)) return false;
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            if (w < 180 || w > 1400 || h < 60 || h > 900) return false;
            if (!IsInToastZone(hwnd, r)) return false;

            var title = new StringBuilder(128);
            GetWindowText(hwnd, title, title.Capacity);
            string t = title.ToString();
            if (IgnoredTitles.Contains(t)) return false;
            return ToastTitles.Contains(t);
        }
        catch { return false; }
    }

    private static bool IsInToastZone(IntPtr hwnd, RECT r)
    {
        try
        {
            var hmon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (hmon == IntPtr.Zero) return false;
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(hmon, ref mi)) return false;
            var m = mi.rcMonitor;
            int mw = m.Right - m.Left, mh = m.Bottom - m.Top;
            bool nearRight = r.Right >= m.Right - Math.Max(220, mw * 14 / 100) && r.Right <= m.Right + 80;
            bool lower = r.Top >= m.Top + mh / 2 - 120 && r.Bottom <= m.Bottom + 40;
            return nearRight && lower;
        }
        catch { return false; }
    }

    private void EnqueueDismiss(IntPtr hwnd)
    {
        if (_pendingSet.Add(hwnd))
            _pending.Add(new PendingDismiss { Hwnd = hwnd, StartedUtc = DateTime.UtcNow });
    }

    private void ProcessPending()
    {
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            var p = _pending[i];
            bool done = DismissOnce(p.Hwnd);
            if (done || (DateTime.UtcNow - p.StartedUtc).TotalSeconds > 4.0)
            {
                _pending.RemoveAt(i);
                _pendingSet.Remove(p.Hwnd);
            }
        }
    }

    /// <summary>Снимает тост кнопкой «Переместить в центр уведомлений» (DismissButton). true — тост снят/уже отсутствует.</summary>
    private static bool DismissOnce(IntPtr hwnd)
    {
        try
        {
            if (hwnd == IntPtr.Zero) return true;
            var root = AutomationElement.FromHandle(hwnd);
            if (root == null) return true;
            var cond = new PropertyCondition(AutomationElement.AutomationIdProperty, "DismissButton");
            for (int i = 0; i < 2; i++)
            {
                var btn = root.FindFirst(TreeScope.Descendants, cond);
                if (btn == null) return true;
                if (!btn.TryGetCurrentPattern(InvokePattern.Pattern, out object? pat)) return false;
                ((InvokePattern)pat).Invoke();
                Thread.Sleep(70);
                btn = root.FindFirst(TreeScope.Descendants, cond);
                if (btn == null) return true;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        _running = false;
        try { _wake.Set(); } catch { }
        try { _thread?.Join(500); } catch { }
    }

    // ---------------- Win32 ----------------

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private sealed class MonitorRects
    {
        public RECT Monitor;
        public RECT Work;
    }

    private static List<MonitorRects> GetMonitors()
    {
        var list = new List<MonitorRects>(2);
        MonitorEnumProc cb = (IntPtr hMon, IntPtr hdc, ref RECT rc, IntPtr data) =>
        {
            try
            {
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(hMon, ref mi))
                    list.Add(new MonitorRects { Monitor = mi.rcMonitor, Work = mi.rcWork });
            }
            catch { }
            return true;
        };
        try { EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero); } catch { }
        GC.KeepAlive(cb);
        return list;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
}
