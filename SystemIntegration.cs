using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using TopIsland.Services;

namespace TopIsland;

public enum IslandMode { Normal, Hidden, Game }

public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ValueName = "TopIsland";

    /// <summary>Постоянная папка установки (не Temp): автозапуск не должен зависеть от временных файлов.</summary>
    public static string InstalledExePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "TopIsland", "TopIsland.exe");

    private static string PreferredExePath()
    {
        try
        {
            var installed = InstalledExePath;
            if (File.Exists(installed)) return installed;
        }
        catch { }
        return Environment.ProcessPath ?? "";
    }

    public static bool IsEnabled()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, false);
            return k?.GetValue(ValueName) is string s && s.Length > 0;
        }
        catch { return false; }
    }

    public static void SetEnabled(bool enabled, string? exePath = null)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (k == null) return;
            if (enabled)
            {
                exePath ??= PreferredExePath();
                if (string.IsNullOrEmpty(exePath)) return;
                // --watchdog: при сбое приложение автоматически поднимется заново; штатный «Выход» завершает и сторож.
                string want = "\"" + exePath + "\" --watchdog";
                if (!string.Equals(k.GetValue(ValueName) as string, want, StringComparison.Ordinal))
                    k.SetValue(ValueName, want);
                // Снимаем возможную блокировку из Диспетчера задач (StartupApproved), иначе Windows не запустит запись.
                try
                {
                    using var a = Registry.CurrentUser.OpenSubKey(ApprovedKey, true);
                    if (a?.GetValue(ValueName) is byte[] flag && flag.Length > 0 && (flag[0] & 1) != 0)
                        a.DeleteValue(ValueName, false);
                }
                catch { }
            }
            else
            {
                k.DeleteValue(ValueName, false);
            }
        }
        catch (Exception ex) { Log.Error("Автозапуск", ex); }
    }
}

public static class MonitorUtil
{
    public static List<MonitorInfo> GetMonitors()
    {
        var result = new List<MonitorInfo>();
        try
        {
            foreach (var s in Screen.AllScreens)
            {
                var mi = new MonitorInfo { DeviceName = s.DeviceName, BoundsPx = s.Bounds, IsPrimary = s.Primary, Scale = 1.0, Dpi = 96 };
                try
                {
                    var pt = new NativeMethods.POINT { X = s.Bounds.Left + s.Bounds.Width / 2, Y = s.Bounds.Top + s.Bounds.Height / 2 };
                    var hmon = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);
                    if (NativeMethods.GetDpiForMonitor(hmon, 0, out uint dx, out _) == 0 && dx >= 72)
                    {
                        mi.Dpi = (int)dx;
                        mi.Scale = dx / 96.0;
                    }
                }
                catch { }
                result.Add(mi);
            }
        }
        catch (Exception ex) { Log.Error("Мониторы", ex); }
        if (result.Count == 0)
        {
            var b = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            result.Add(new MonitorInfo { DeviceName = @"\\.\DISPLAY1", BoundsPx = b, IsPrimary = true, Scale = 1.0, Dpi = 96 });
        }
        return result;
    }
}

public sealed class ForegroundInfo
{
    public IntPtr Hwnd;
    public uint Pid;
    public string Exe = "";
    public string ClassName = "";
    public NativeMethods.RECT Rect;
}

public static class TrayIndicators
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint idThread);

    /// <summary>Короткая метка раскладки клавиатуры активного окна (РУС, ENG, …).</summary>
    public static string KeyboardLayoutLabel()
    {
        try
        {
            IntPtr h = GetForegroundWindow();
            uint tid = h != IntPtr.Zero ? GetWindowThreadProcessId(h, out _) : 0;
            IntPtr hkl = GetKeyboardLayout(tid);
            int langId = (int)((long)hkl & 0xFFFF);
            if (langId == 0) return "—";
            string iso = "";
            try { iso = System.Globalization.CultureInfo.GetCultureInfo(langId).TwoLetterISOLanguageName; } catch { }
            return iso switch
            {
                "ru" => "РУС",
                "en" => "ENG",
                "uk" => "УКР",
                "be" => "БЕЛ",
                "de" => "DEU",
                "fr" => "FRA",
                "es" => "ESP",
                "it" => "ITA",
                "pl" => "POL",
                "kk" => "КАЗ",
                "tr" => "TUR",
                "pt" => "POR",
                "zh" => "中文",
                "ja" => "日本語",
                "ko" => "한국어",
                _ => string.IsNullOrEmpty(iso) ? "—" : iso.ToUpperInvariant(),
            };
        }
        catch { return "—"; }
    }

    /// <summary>Заряд батареи в процентах и признак питания от сети.</summary>
    public static bool TryGetBattery(out int percent, out bool charging)
    {
        percent = 0;
        charging = false;
        try
        {
            var ps = System.Windows.Forms.SystemInformation.PowerStatus;
            if (ps.BatteryChargeStatus == System.Windows.Forms.BatteryChargeStatus.NoSystemBattery ||
                ps.BatteryChargeStatus == System.Windows.Forms.BatteryChargeStatus.Unknown) return false;
            float life = ps.BatteryLifePercent;
            if (float.IsNaN(life) || life < 0f || life > 1.001f) return false;
            percent = (int)Math.Round(Math.Clamp(life, 0f, 1f) * 100f);
            charging = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
            return true;
        }
        catch { return false; }
    }

    // Перечисление сетевых интерфейсов может занимать десятки миллисекунд (особенно при смене сети),
    // поэтому на UI-потоке отдаём кэш, а обновление уводим в фоновую задачу.
    private static int _internetKnown;
    private static int _internetRefreshing;
    private static long _internetNextRefreshAt;
    private static volatile bool _internetAvailable;

    public static bool HasInternet()
    {
        long now = Environment.TickCount64;
        if (Volatile.Read(ref _internetKnown) == 0)
        {
            bool initial;
            try { initial = System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable(); }
            catch { initial = false; }
            _internetAvailable = initial;
            Volatile.Write(ref _internetNextRefreshAt, now + 3000);
            Volatile.Write(ref _internetKnown, 1);
            return initial;
        }
        if (now >= Volatile.Read(ref _internetNextRefreshAt)
            && Interlocked.CompareExchange(ref _internetRefreshing, 1, 0) == 0)
        {
            Volatile.Write(ref _internetNextRefreshAt, now + 3000);
            Task.Run(() =>
            {
                try { _internetAvailable = System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable(); }
                catch { }
                finally
                {
                    Volatile.Write(ref _internetNextRefreshAt, Environment.TickCount64 + 3000);
                    Volatile.Write(ref _internetRefreshing, 0);
                }
            });
        }
        return _internetAvailable;
    }
}

public static class ForegroundDetector
{
    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
        "MultitaskingViewFrame", "ForegroundStaging", "XamlExplorerHostIslandWindow", "SysListView32",
        "DV2ControlHost", "NotifyIconOverflowWindow", "TaskListThumbnailWnd", "EdgeUiInputTopWndClass",
    };

    public static readonly HashSet<string> BrowserExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "firefox.exe", "opera.exe", "brave.exe", "yandex.exe", "vivaldi.exe", "iexplore.exe", "browser.exe", "arc.exe",
    };

    public static readonly HashSet<string> MediaExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "vlc.exe", "mpv.exe", "wmplayer.exe", "mpc-hc64.exe", "mpc-hc.exe", "mpc-be64.exe", "mpc-be.exe",
        "potplayermini64.exe", "potplayer64.exe", "potplayermini.exe", "obs64.exe", "obs32.exe",
        "video.ui.exe", "music.ui.exe", "microsoft.media.player.exe", "explorer.exe", "photos.exe", "applicationframehost.exe",
    };

    public static readonly HashSet<string> NonGameExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "powerpnt.exe", "winword.exe", "excel.exe", "acrord32.exe", "acrobat.exe", "acrord64.exe",
        "applicationframehost.exe", "notepad.exe", "wordpad.exe", "code.exe", "devenv.exe",
        "windowsterminal.exe", "wt.exe", "powershell.exe", "pwsh.exe", "cmd.exe", "telegram.exe", "discord.exe",
        "opencode-desktop.exe", "opencode.exe", "rune.exe", "ms-teams.exe", "teams.exe", "outlook.exe", "onenote.exe",
        "obsidian.exe", "notion.exe", "idea64.exe", "pycharm64.exe", "sublime_text.exe", "slack.exe", "zoom.exe",
        "wps.exe", "wpp.exe", "et.exe", "explorer.exe",
    };

    // Кэш имени exe по PID: активное окно проверяется регулярно, а OpenProcess каждый раз — лишняя нагрузка.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, string> ExeCache = new();
    private static long _exeCacheClearedAtTicks;

    private static string GetExeCached(uint pid)
    {
        if (ExeCache.TryGetValue(pid, out var name)) return name;
        // Периодически чистим кэш, чтобы закрытые процессы не копились.
        long now = Environment.TickCount64;
        if (now - _exeCacheClearedAtTicks > 60_000)
        {
            _exeCacheClearedAtTicks = now;
            ExeCache.Clear();
        }
        name = NativeMethods.GetProcessExeName(pid);
        if (!string.IsNullOrEmpty(name)) ExeCache[pid] = name;
        return name;
    }

    public static ForegroundInfo? Get()
    {
        try
        {
            IntPtr h = NativeMethods.GetForegroundWindow();
            if (h == IntPtr.Zero) return null;
            NativeMethods.GetWindowThreadProcessId(h, out uint pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId) return null;
            if (!NativeMethods.IsWindowVisible(h)) return null;
            var sb = new System.Text.StringBuilder(256);
            NativeMethods.GetClassName(h, sb, sb.Capacity);
            string cls = sb.ToString();
            if (ShellClasses.Contains(cls)) return null;

            int cloaked = 0;
            try { NativeMethods.DwmGetWindowAttribute(h, NativeMethods.DWMWA_CLOAKED, out cloaked, sizeof(int)); } catch { }
            if (cloaked != 0) return null;

            if (!NativeMethods.GetWindowRect(h, out var r)) return null;
            if (r.Right - r.Left < 200 || r.Bottom - r.Top < 200) return null;

            string exe = GetExeCached(pid);
            return new ForegroundInfo { Hwnd = h, Pid = pid, Exe = exe, ClassName = cls, Rect = r };
        }
        catch { return null; }
    }

    /// <summary>Активное окно принадлежит самому Top Island (например, идёт ввод текста в карточке).</summary>
    public static bool IsOwnProcessForeground()
    {
        try
        {
            IntPtr h = NativeMethods.GetForegroundWindow();
            if (h == IntPtr.Zero) return false;
            NativeMethods.GetWindowThreadProcessId(h, out uint pid);
            return pid == (uint)Environment.ProcessId;
        }
        catch { return false; }
    }
}
