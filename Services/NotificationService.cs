using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Foundation;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace TopIsland.Services;

public sealed class NotificationService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<uint, DateTime> _known = new();
    private DispatcherTimer? _timer;
    private DispatcherTimer? _debounce;
    private bool _polling;
    private bool _initialized;
    private bool _disposed;
    private bool _eventSubscribed;
    private DateTime _startedUtc;
    private UserNotificationListener? _listener;
    private int _failCount;

    // Опрос журнала уведомлений WinRT даже в покое стоит несколько процентов CPU,
    // поэтому включаем его только когда уведомления реально нужны (не DND/офис/скрытый остров),
    // а в активном режиме опираемся на наблюдение за файлом журнала и редкий страховочный опрос.
    private bool _wanted;
    private bool _initialPending;
    private int _activeGen;
    private bool _watcherOk;
    private FileSystemWatcher? _watcher;
    private long _suppressWatchUntilTicks;
    private static readonly string JournalDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Microsoft", "Windows", "Notifications");

    public event Action<AlertItem>? NotificationReceived;
    /// <summary>Сигнал «в журнале появилось новое уведомление»: будит подавитель системных тостов, не дожидаясь опроса.</summary>
    public event Action? Activity;

    public NotificationService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public void Start()
    {
        _startedUtc = DateTime.UtcNow;
        // Таймер — только страховка: основной сигнал — событие NotificationChanged,
        // а если оно недоступно — изменение файла журнала уведомлений.
        _timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromMilliseconds(2500) };
        _timer.Tick += async (_, _) => await PollAsync(false);
        _debounce = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromMilliseconds(280) };
        _debounce.Tick += async (_, _) =>
        {
            _debounce?.Stop();
            await PollAsync(false);
        };
        _ = InitAsync();
    }

    /// <summary>Включает/выключает опрос журнала (например, выключаем в DND и офисном режиме).</summary>
    public void SetActive(bool active)
    {
        if (_disposed) return;
        if (_wanted == active)
        {
            if (active && _listener != null && _timer != null && !_timer.IsEnabled) BeginActive();
            return;
        }
        _wanted = active;
        _activeGen++;
        if (!active)
        {
            _initialPending = false;
            _initialized = false;
            _debounce?.Stop();
            _timer?.Stop();
            StopWatcher();
            return;
        }
        if (_listener != null) BeginActive();
        else _initialPending = true;
    }

    private void BeginActive()
    {
        if (_disposed || !_wanted || _listener == null) return;
        EnsureWatcher();
        ApplyPollInterval();
        if (_timer != null && !_timer.IsEnabled) _timer.Start();
        _initialized = false;
        _initialPending = true;
        // Поглощаем уведомления, пришедшие пока опрос был выключен, без всплывающих алертов.
        if (!_polling) _ = PollAsync(initial: true);
    }

    private void ApplyPollInterval()
    {
        if (_timer == null) return;
        // С наблюдателем за журналом хватает редкой страховки; без него — обычный опрос.
        int ms = _watcherOk && _eventSubscribed ? 30000
            : _watcherOk ? 8000
            : _eventSubscribed ? 15000
            : 2500;
        var want = TimeSpan.FromMilliseconds(ms);
        if (_timer.Interval == want) return;
        bool was = _timer.IsEnabled;
        _timer.Stop();
        _timer.Interval = want;
        if (was) _timer.Start();
    }

    private void EnsureWatcher()
    {
        if (_watcherOk || _watcher != null) return;
        try
        {
            if (!Directory.Exists(JournalDir)) return;
            var w = new FileSystemWatcher(JournalDir)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = false,
            };
            w.Changed += OnJournalChanged;
            w.Created += OnJournalChanged;
            w.Renamed += OnJournalRenamed;
            w.Error += (_, _) =>
            {
                _watcherOk = false;
                try { _dispatcher.BeginInvoke(new Action(() => { if (_wanted) ApplyPollInterval(); }), DispatcherPriority.Background); } catch { }
            };
            w.EnableRaisingEvents = true;
            _watcher = w;
            _watcherOk = true;
        }
        catch (Exception ex)
        {
            _watcherOk = false;
            try { _watcher?.Dispose(); } catch { }
            _watcher = null;
            Log.Info("Журнал уведомлений: наблюдение за журналом недоступно (" + ex.GetType().Name + ")");
        }
    }

    private void StopWatcher()
    {
        _watcherOk = false;
        var w = _watcher;
        _watcher = null;
        if (w == null) return;
        try { w.EnableRaisingEvents = false; } catch { }
        try { w.Changed -= OnJournalChanged; w.Created -= OnJournalChanged; w.Renamed -= OnJournalRenamed; } catch { }
        try { w.Dispose(); } catch { }
    }

    private void OnJournalRenamed(object sender, RenamedEventArgs e) => OnJournalActivity(e.Name);

    private void OnJournalChanged(object sender, FileSystemEventArgs e) => OnJournalActivity(e.Name);

    private void OnJournalActivity(string? name)
    {
        if (_disposed || !_wanted) return;
        // Реагируем только на запись самого журнала и WAL (shm меняется и при чтении).
        if (string.IsNullOrEmpty(name)) return;
        if (!name.Equals("wpndatabase.db", StringComparison.OrdinalIgnoreCase)
            && !name.Equals("wpndatabase.db-wal", StringComparison.OrdinalIgnoreCase)) return;
        // Не ловим собственный опрос: после чтения журнала даём небольшую паузу.
        if (DateTime.UtcNow.Ticks < System.Threading.Volatile.Read(ref _suppressWatchUntilTicks)) return;
        try
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (_disposed || !_wanted || _debounce == null) return;
                if (DateTime.UtcNow.Ticks < System.Threading.Volatile.Read(ref _suppressWatchUntilTicks)) return;
                _debounce.Stop();
                _debounce.Start();
                try { Activity?.Invoke(); } catch { }
            }), DispatcherPriority.Background);
        }
        catch { }
    }

    private void OnNotificationChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args)
    {
        if (_disposed || !_wanted) return;
        try
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (_disposed || !_wanted || _debounce == null) return;
                _debounce.Stop();
                _debounce.Start();
                try { Activity?.Invoke(); } catch { }
            }), DispatcherPriority.Background);
        }
        catch { }
    }

    private async Task InitAsync()
    {
        try
        {
            var l = UserNotificationListener.Current;
            var access = await l.RequestAccessAsync();
            if (_disposed) return;
            if (access != UserNotificationListenerAccessStatus.Allowed)
            {
                Log.Info("Журнал уведомлений: доступ не разрешён (" + access + ")");
                return;
            }
            _listener = l;
            try
            {
                l.NotificationChanged += OnNotificationChanged;
                _eventSubscribed = true;
            }
            catch (Exception ex)
            {
                Log.Info("Журнал уведомлений: событие недоступно, используется опрос (" + ex.GetType().Name + ")");
            }
            if (_wanted) BeginActive();
        }
        catch (Exception ex)
        {
            Log.Error("Журнал уведомлений: инициализация", ex);
        }
    }

    private async Task PollAsync(bool initial)
    {
        var listener = _listener;
        if (listener == null || _polling || _disposed || !_wanted) return;
        _polling = true;
        _initialPending = false;
        int gen = _activeGen;
        try
        {
            var list = await listener.GetNotificationsAsync(NotificationKinds.Toast);
            if (_disposed || !_wanted || gen != _activeGen) return;
            var fresh = new List<UserNotification>();
            foreach (var n in list)
            {
                uint id;
                DateTime createdUtc;
                try
                {
                    id = n.Id;
                    // CreationTime is a DateTimeOffset: keep everything in UTC so the
                    // "new since start" check is not skewed by the local time zone.
                    createdUtc = n.CreationTime.UtcDateTime;
                }
                catch { continue; }

                if (_known.ContainsKey(id)) continue;
                _known[id] = createdUtc;
                if (!initial && _initialized && createdUtc >= _startedUtc.AddSeconds(-3))
                    fresh.Add(n);
            }

            if (_known.Count > 500)
            {
                foreach (var oldKey in _known.OrderBy(k => k.Value).Take(_known.Count - 350).Select(k => k.Key).ToList())
                    _known.Remove(oldKey);
            }

            _initialized = true;
            _failCount = 0;

            if (fresh.Count > 0)
            {
                try { Activity?.Invoke(); } catch { }
            }
            foreach (var n in fresh.OrderBy(x => x.CreationTime))
            {
                try
                {
                    var alert = await BuildAlertAsync(n);
                    if (alert != null) NotificationReceived?.Invoke(alert);
                }
                catch (Exception ex) { Log.Error("Уведомление: разбор", ex); }
            }
        }
        catch (Exception ex)
        {
            _failCount++;
            if (_failCount <= 3) Log.Error("Журнал уведомлений: опрос", ex);
        }
        finally
        {
            _polling = false;
            System.Threading.Volatile.Write(ref _suppressWatchUntilTicks, DateTime.UtcNow.AddMilliseconds(350).Ticks);
            if (!_disposed && _wanted && _initialPending) _ = PollAsync(true);
        }
    }

    private static async Task<AlertItem?> BuildAlertAsync(UserNotification n)
    {
        string appName = "", aumid = "";
        uint avatarColor = ColorForApp("");
        try
        {
            var ai = n.AppInfo;
            if (ai != null)
            {
                try { aumid = ai.AppUserModelId ?? ""; } catch { }
                try { appName = ai.DisplayInfo?.DisplayName ?? ""; } catch { }
            }
        }
        catch (NotImplementedException) { }
        catch { }

        if (string.IsNullOrWhiteSpace(appName)) appName = FriendlyNotifApp(aumid);

        var visual = n.Notification?.Visual;
        if (visual == null) return null;

        var texts = new List<string>();
        try
        {
            NotificationBinding? chosen = null;
            foreach (var b in visual.Bindings)
            {
                List<string> t = new();
                try
                {
                    foreach (var el in b.GetTextElements())
                    {
                        string s = (el.Text ?? "").Trim();
                        if (s.Length > 0 && !t.Contains(s)) t.Add(s);
                    }
                }
                catch { }
                if (t.Count == 0) continue;
                string tmpl = "";
                try { tmpl = b.Template.ToString(); } catch { }
                if (tmpl.Contains("ToastGeneric", StringComparison.OrdinalIgnoreCase)) { chosen = b; texts = t; break; }
                if (chosen == null) { chosen = b; texts = t; }
            }
        }
        catch { }

        if (texts.Count == 0) return null;

        string title = texts[0];
        string body = texts.Count > 1 ? string.Join("\n", texts.Skip(1)) : "";

        ImageSource? logo = null;
        try
        {
            var ai = n.AppInfo;
            if (ai?.DisplayInfo != null)
            {
                var streamRef = ai.DisplayInfo.GetLogo(new Size(64, 64));
                logo = await ImageUtil.LoadAsync(streamRef);
            }
        }
        catch { }

        avatarColor = ColorForApp(appName + " " + aumid);

        var alert = new AlertItem
        {
            Kind = AlertKind.Notification,
            Id = "notif-" + n.Id,
            Time = n.CreationTime.LocalDateTime,
            AppName = appName,
            AppId = aumid,
            Title = title,
            Body = body,
            Avatar = logo,
            AvatarLetter = string.IsNullOrWhiteSpace(appName) ? "У" : appName.Substring(0, 1),
            AvatarColor = avatarColor,
            Eyebrow = appName,
        };
        return alert;
    }

    public static string FriendlyNotifApp(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return "Уведомление";
        string a = aumid.ToLowerInvariant();
        if (a.Contains("telegram")) return "Telegram";
        if (a.Contains("discord")) return "Discord";
        if (a.Contains("whatsapp")) return "WhatsApp";
        if (a.Contains("chrome")) return "Google Chrome";
        if (a.Contains("msedge")) return "Microsoft Edge";
        if (a.Contains("firefox")) return "Firefox";
        if (a.Contains("yandex")) return "Яндекс";
        if (a.Contains("spotify")) return "Spotify";
        if (a.Contains("steam")) return "Steam";
        if (a.Contains("vk")) return "VK";
        if (a.Contains("hydra")) return "Hydra";
        if (a.Contains("v2ray")) return "v2RayTun";
        var parts = aumid.Split('!', '.');
        for (int i = parts.Length - 1; i >= 0; i--)
            if (parts[i].Length > 2) return parts[i];
        return "Уведомление";
    }

    public static uint ColorForApp(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return 0xFF6A5C;
        string a = key.ToLowerInvariant();
        if (a.Contains("telegram")) return 0xFF229ED9;
        if (a.Contains("discord")) return 0xFF5865F2;
        if (a.Contains("whatsapp")) return 0xFF25D366;
        if (a.Contains("chrome")) return 0xFF4285F4;
        if (a.Contains("spotify")) return 0xFF1DB954;
        if (a.Contains("steam")) return 0xFF1B2838;
        if (a.Contains("yandex")) return 0xFFFC3F1D;
        if (a.Contains("hydra")) return 0xFF7C3AED;
        if (a.Contains("v2ray")) return 0xFF10B981;
        (uint, uint, uint)[] palette =
        {
            (0xFF6A5C, 0xFF6A5C, 0xFF6A5C), (0xFF8B5CF6, 0xFF8B5CF6, 0xFF8B5CF6), (0xFFF59E0B, 0xFFF59E0B, 0xFFF59E0B),
            (0xFF10B981, 0xFF10B981, 0xFF10B981), (0xFFEC4899, 0xFFEC4899, 0xFFEC4899), (0xFF3B82F6, 0xFF3B82F6, 0xFF3B82F6),
        };
        int hash = 0;
        foreach (char c in a) hash = (hash * 31 + c) & 0x7FFFFFFF;
        return palette[hash % palette.Length].Item1;
    }

    public void Dispose()
    {
        _disposed = true;
        _wanted = false;
        try { _timer?.Stop(); } catch { }
        try { _debounce?.Stop(); } catch { }
        StopWatcher();
        if (_eventSubscribed && _listener != null)
        {
            try { _listener.NotificationChanged -= OnNotificationChanged; } catch { }
            _eventSubscribed = false;
        }
    }
}
