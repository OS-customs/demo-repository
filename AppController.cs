using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using TopIsland.Services;
using TopIsland.UI;
using WF = System.Windows.Forms;

namespace TopIsland;

public enum SettingsChangeKind { Behavior, Theme, Appearance, Monitors }

public sealed class AppController : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Application _wpfApp;
    private DispatcherTimer? _modeTimer;
    private readonly Dictionary<string, string> _lastCompactLog = new();
    private DispatcherTimer? _alertTimer;
    private WF.NotifyIcon? _tray;
    private System.Drawing.Icon? _trayIcon;
    private WF.ToolStripMenuItem? _autoStartMenuItem;
    private WF.ToolStripMenuItem? _dndMenuItem;
    private WF.ToolStripMenuItem? _hoverMenuItem;
    private WF.ToolStripMenuItem? _officeMenuItem;
    private ToastSuppressor? _toastSuppressor;
    private bool _exiting;
    private string _lastFgKey = "\u0001";
    private bool _officePrevValid;
    private bool _officePrevNotifications, _officePrevTranslateNotifications, _officePrevTranslateClipboard, _officePrevSound, _officePrevDnd, _officePrevHover;
    private readonly Dictionary<string, IslandMode> _modes = new();
    private readonly Dictionary<string, string> _gameExe = new();
    private IntPtr _fgHook = IntPtr.Zero;
    private NativeMethods.WinEventDelegate? _fgHookProc;
    private int _fgCheckQueued;
    private bool _ccuActive;

    private readonly Queue<AlertItem> _alertQueue = new();
    private DateTime _alertUntil = DateTime.MaxValue;
    private DateTime _nextQueueAt = DateTime.MinValue;
    private DateTime _lastPingAt = DateTime.MinValue;

    public AppSettings Settings { get; private set; }
    public ThemeRuntime Theme { get; private set; }
    public WeatherService Weather { get; }
    public StatsService Stats { get; }
    public AudioService Audio { get; }
    public MediaService Media { get; }
    public TranslationService Translation { get; }
    public NotificationService Notifications { get; }
    public ClipboardWatcher Clipboard { get; }
    public TimerService Timers { get; }
    public ControlCenterService Control { get; }
    public WifiService Wifi { get; }
    public BluetoothService Bt { get; }
    public CcuService Ccu { get; }
    private int _ccuPending;
    private DispatcherTimer? _displayDebounce;
    private bool _sysEventsHooked;
    public List<MonitorInfo> Monitors { get; private set; } = new();
    public List<IslandWindow> Windows { get; } = new();
    public AlertItem? CurrentAlert { get; private set; }

    public AppController(Dispatcher dispatcher, Application wpfApp)
    {
        _dispatcher = dispatcher;
        _wpfApp = wpfApp;
        Settings = Storage.Load<AppSettings>(Storage.SettingsPath);
        Settings.Scale = Math.Clamp(Settings.Scale, 0.8, 1.2);
        Settings.BgOpacity = Math.Clamp(Settings.BgOpacity, 0.45, 1.0);
        if (Themes.All.All(t => !string.Equals(t.Id, Settings.Theme, StringComparison.OrdinalIgnoreCase))) Settings.Theme = "classic";
        Theme = ThemeRuntime.Resolve(Settings);
        ThemeBridge.Publish(Theme);

        Audio = new AudioService();
        Weather = new WeatherService(dispatcher);
        Stats = new StatsService(dispatcher);
        Media = new MediaService(dispatcher, Audio);
        Translation = new TranslationService();
        Notifications = new NotificationService(dispatcher);
        Clipboard = new ClipboardWatcher(dispatcher);
        Timers = new TimerService(dispatcher);
        Control = new ControlCenterService(dispatcher);
        Wifi = new WifiService(dispatcher);
        Bt = new BluetoothService(dispatcher);
        Ccu = new CcuService();
        // Температуру GPU (и резервную загрузку, если PDH недоступен) берём из локального центра MECHREVO.
        Stats.CcuProvider = () => Ccu.Snapshot;
    }

    private List<IslandWindow> Snapshot() => Windows.ToList();

    public void Start()
    {
        // Автозапуск: применяем настройку при каждом старте, чтобы запись в Run всегда была актуальной.
        StartupManager.SetEnabled(Settings.StartWithWindows);

        Monitors = MonitorUtil.GetMonitors();
        CreateWindows();

        Weather.Updated += () => { foreach (var w in Snapshot()) w.OnWeatherUpdated(); };
        Stats.Updated += () => { foreach (var w in Snapshot()) w.OnStatsUpdated(); };
        Media.TrackChanged += () => { foreach (var w in Snapshot()) w.OnMediaTrackChanged(); };
        Media.Updated += () => { foreach (var w in Snapshot()) w.OnMediaUpdated(); };
        Timers.Tick += () => { foreach (var w in Snapshot()) w.OnTimersTick(); };
        Timers.StateChanged += () => { foreach (var w in Snapshot()) w.OnTimersStateChanged(); };
        Timers.TimerFinished += OnTimerFinished;
        Timers.ReminderDue += OnReminderDue;
        Notifications.NotificationReceived += OnNotificationReceived;
        // Как только в журнале появилось новое уведомление — будим подавитель системных тостов (частый скан на 4,5 с).
        Notifications.Activity += () => { try { _toastSuppressor?.Pulse(); } catch { } };
        Clipboard.ForeignTextCopied += OnForeignClipboardText;
        Control.Updated += () =>
        {
            SyncWifiService();
            SyncBtService();
            foreach (var w in Snapshot()) w.OnControlUpdated();
        };
        Wifi.Updated += () => { foreach (var w in Snapshot()) w.OnWifiUpdated(); };
        Wifi.ConnectionChanged += () => { _ = Control.RefreshAsync(); };
        Bt.Updated += () => { foreach (var w in Snapshot()) w.OnBtUpdated(); };
        Ccu.Updated += () =>
        {
            // события приходят из сетевого потока — схлопываем в одно обновление UI
            if (System.Threading.Interlocked.Exchange(ref _ccuPending, 1) == 1) return;
            _dispatcher.BeginInvoke(new Action(() =>
            {
                System.Threading.Interlocked.Exchange(ref _ccuPending, 0);
                if (_exiting) return;
                foreach (var w in Snapshot()) w.OnCcuUpdated();
            }));
        };

        Weather.Start();
        Stats.Start();
        // Стартовое правило «пауза в другом приложении не показывается» должно знать активное окно
        // уже при первом опросе SMTC.
        Media.SetForegroundExe(ForegroundDetector.Get()?.Exe ?? "");
        Media.Start();
        Notifications.Start();
        SyncNotificationPolling();
        Clipboard.Start();
        Timers.Start();
        Control.Start();
        Ccu.Start();

        // Показываем уведомления в острове вместо стандартных всплывающих окон Windows.
        _toastSuppressor = new ToastSuppressor(() => !_exiting && Settings.Enabled && (Settings.ShowNotifications || Settings.DoNotDisturb));
        _toastSuppressor.Start();

        _modeTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(900), DispatcherPriority.Background, (_, _) => CheckForeground(), _dispatcher);
        _modeTimer.Start();
        // Мгновенная реакция на смену активного окна через WinEvent-хук; таймер остаётся страховкой
        // для изменения геометрии окон (перемещение/разворачивание) и пересчёта перекрытия.
        try
        {
            _fgHookProc = new NativeMethods.WinEventDelegate(OnForegroundWinEvent);
            _fgHook = NativeMethods.SetWinEventHook(NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero, _fgHookProc, 0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
        }
        catch (Exception ex) { Log.Error("Хук активного окна", ex); }
        // Таймер алертов запускается только когда есть активное уведомление или очередь (см. EnsureAlertTimer).
        _alertTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background, (_, _) => AlertTick(), _dispatcher);

        SetupTray();
        HookSystemEvents();
        CheckForeground();
        Log.Info($"Автозапуск с Windows: {(StartupManager.IsEnabled() ? "включён" : "выключен")} (настройка: {Settings.StartWithWindows})");
        Log.Info($"TopIsland запущен: окон {Windows.Count}, мониторов {Monitors.Count}");
    }

    // Реакция на смену дисплеев и пробуждение после сна: пересоздаём окна под актуальную
    // топологию и сбрасываем GPU-счётчики, чтобы после выхода из сна ничего не «залипало».
    private void HookSystemEvents()
    {
        try
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
            _sysEventsHooked = true;
        }
        catch (Exception ex) { Log.Error("Системные события", ex); }
    }

    private void UnhookSystemEvents()
    {
        if (!_sysEventsHooked) return;
        _sysEventsHooked = false;
        try { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
        try { Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_exiting) return;
        try
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (_exiting) return;
                _displayDebounce ??= new DispatcherTimer(TimeSpan.FromMilliseconds(700), DispatcherPriority.Background, (_, _) =>
                {
                    _displayDebounce!.Stop();
                    RefreshMonitorsAndWindows();
                }, _dispatcher);
                _displayDebounce.Stop();
                _displayDebounce.Start();
            }));
        }
        catch { }
    }

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (_exiting || e.Mode != Microsoft.Win32.PowerModes.Resume) return;
        try
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (_exiting) return;
                Log.Info("Пробуждение системы: обновляю службы и окна");
                try { Stats.OnResume(); } catch { }
                try { Ccu.RequestReconnect(); } catch { }
                OnDisplaySettingsChanged(this, EventArgs.Empty);
                CheckForeground();
            }));
        }
        catch { }
    }

    private void RefreshMonitorsAndWindows()
    {
        if (_exiting) return;
        try
        {
            var fresh = MonitorUtil.GetMonitors();
            if (fresh.Count == 0) return;
            bool same = fresh.Count == Monitors.Count;
            if (same)
            {
                for (int i = 0; i < fresh.Count; i++)
                {
                    var a = fresh[i]; var b = Monitors[i];
                    if (a.DeviceName != b.DeviceName || a.BoundsPx != b.BoundsPx || Math.Abs(a.Scale - b.Scale) > 0.001)
                    { same = false; break; }
                }
            }
            if (same) { CheckForeground(); return; }
            Log.Info($"Дисплеи изменились: было {Monitors.Count}, стало {fresh.Count} — перестраиваю окна");
            Monitors = fresh;
            RebuildWindows();
        }
        catch (Exception ex) { Log.Error("Перестроение по дисплеям", ex); }
    }

    private void CreateWindows()
    {
        foreach (var w in Snapshot()) w.CloseQuietly();
        Windows.Clear();
        var targets = Settings.BothMonitors ? Monitors : Monitors.Where(m => m.IsPrimary).ToList();
        if (targets.Count == 0) targets = Monitors.Take(1).ToList();
        foreach (var mon in targets)
        {
            var w = new IslandWindow(this, mon);
            Windows.Add(w);
            w.Show();
        }
    }

    private void RebuildWindows()
    {
        _modes.Clear();
        _gameExe.Clear();
        _ccuActive = false;
        CreateWindows();
        CheckForeground();
    }

    private void OnForegroundWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (_exiting) return;
        // Событий может прилететь много подряд (alt-tab, переключение окон) — схлопываем в одну проверку.
        if (System.Threading.Interlocked.Exchange(ref _fgCheckQueued, 1) == 1) return;
        try
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                System.Threading.Interlocked.Exchange(ref _fgCheckQueued, 0);
                if (!_exiting) CheckForeground();
            }), DispatcherPriority.Background);
        }
        catch { System.Threading.Interlocked.Exchange(ref _fgCheckQueued, 0); }
    }

    private void SyncControlFast() => Control.SetFast(Windows.Any(w => w.IsShowingControlTab));

    private void SyncCcuActive()
    {
        bool active = Windows.Any(w => w.IsShowingCcuControls);
        if (active == _ccuActive) return;
        _ccuActive = active;
        Ccu.SetActive(active);
    }

    /// <summary>Вызывается окном при открытии/смене вкладки/сворачивании: подстраивает активность сервисов под видимый UI.</summary>
    public void NotifyIslandUiChanged()
    {
        if (_exiting) return;
        SyncControlFast();
        SyncCcuActive();
        SyncWifiService();
        SyncBtService();
    }

    // ---------------- Режимы по мониторам ----------------

    private void CheckForeground()
    {
        if (_exiting) return;
        var fg = ForegroundDetector.Get();
        // Медиа-правило: пауза из другого приложения не показывается. Своё окно (ввод текста в карточке)
        // не считаем сменой приложения — оставляем прежний exe, чтобы пилюля не менялась во время ввода.
        if (!ForegroundDetector.IsOwnProcessForeground())
            Media.SetForegroundExe(fg?.Exe ?? "");
        string fgKey = fg == null ? "" : $"{fg.Hwnd}|{fg.Exe}|{fg.ClassName}";
        bool fgChanged = fgKey != _lastFgKey;
        _lastFgKey = fgKey;
        bool anyGame = false;
        foreach (var mon in Monitors)
        {
            IslandMode mode = IslandMode.Normal;
            bool covered = false;
            if (fg != null)
            {
                var b = mon.BoundsPx;
                bool covers = fg.Rect.Left <= b.Left + 1 && fg.Rect.Top <= b.Top + 1 && fg.Rect.Right >= b.Right - 1 && fg.Rect.Bottom >= b.Bottom - 1;
                if (covers)
                {
                    covered = true;
                    bool special = ForegroundDetector.BrowserExes.Contains(fg.Exe) || ForegroundDetector.MediaExes.Contains(fg.Exe);
                    bool nonGame = ForegroundDetector.NonGameExes.Contains(fg.Exe);
                    bool sameGame = _gameExe.TryGetValue(mon.DeviceName, out var prevExe) && string.Equals(prevExe, fg.Exe, StringComparison.OrdinalIgnoreCase);
                    bool isGame = false;
                    if (!special && !nonGame)
                    {
                        // Офисные/браузерные/медийные приложения исключены выше; для остальных порог GPU чуть выше,
                        // чтобы развёрнутое GPU-ускоренное приложение не включало игровой оверлей.
                        // Если данные о GPU ещё не готовы, не считаем любое полноэкранное окно игрой:
                        // иначе остров мог бы пропасть при запуске системы. Учитываем только уже
                        // начавшуюся игру (sameGame) — через секунду счётчики GPU появятся.
                        if (Stats.Current.HasGpu)
                        {
                            if (Stats.Current.GpuUtil >= 18 || sameGame) isGame = true;
                        }
                        else if (sameGame) isGame = true;
                    }
                    if (isGame) _gameExe[mon.DeviceName] = fg.Exe;
                    else _gameExe.Remove(mon.DeviceName);
                    if (isGame)
                        // Игровой оверлей важнее автоскрытия: если он включён, остров с компактной
                        // статистикой остаётся видимым поверх игры. «Скрывать в играх» действует,
                        // только когда оверлей выключен.
                        mode = Settings.GameOverlay ? IslandMode.Game : (Settings.AutoHideGames ? IslandMode.Hidden : IslandMode.Normal);
                    else
                        // С включённым компактным режимом остров не прячется от развёрнутых окон,
                        // а остаётся маленьким язычком у кромки — как панель задач.
                        mode = (Settings.AutoHideFullscreen && !Settings.AdaptiveCompact) ? IslandMode.Hidden : IslandMode.Normal;
                }
            }
            if (!covered) _gameExe.Remove(mon.DeviceName);
            _modes[mon.DeviceName] = mode;
            if (mode == IslandMode.Game) anyGame = true;
            var win = Windows.FirstOrDefault(w => w.Monitor.DeviceName == mon.DeviceName);
            if (win != null)
            {
                bool compact = Settings.AdaptiveCompact && mode == IslandMode.Normal && fg != null && OverlapsTopZone(fg, mon);
                // Пишем в журнал только фактические переходы режима/компактности, а не каждую смену окна:
                // синхронная запись в файл на каждом Alt-Tab больше не тормозит переключение приложений.
                string stateSig = $"mode={mode} compact={compact} adaptive={Settings.AdaptiveCompact}";
                if (!_lastCompactLog.TryGetValue(mon.DeviceName, out var prevCompactLog) || prevCompactLog != stateSig)
                {
                    _lastCompactLog[mon.DeviceName] = stateSig;
                    string fgDesc = fg == null ? "fg=null" : $"fg={fg.Exe}/{fg.ClassName} rect={fg.Rect.Left},{fg.Rect.Top},{fg.Rect.Right},{fg.Rect.Bottom}";
                    Log.Info($"Compact: {fgDesc} {stateSig} mon={mon.DeviceName} cx={mon.CenterX} scale={mon.Scale}");
                }
                win.SetMode(mode);
                win.SetCompact(compact);
            }
        }

        // Сменилось активное окно (или раскладка в нём) — сразу обновляем индикаторы простоя (РУС/ENG и т.п.).
        if (fgChanged) foreach (var w in Snapshot()) w.OnForegroundChanged();

        // живая телеметрия MECHREVO нужна, пока открыта карточка острова (режимы на главной и в центре управления)
        SyncCcuActive();
        SyncControlFast();
        SyncWifiService();
        SyncBtService();

        bool needPing = anyGame || Windows.Any(w => w.IsShowingStatsTab);
        if (needPing)
        {
            if ((DateTime.UtcNow - _lastPingAt).TotalMilliseconds >= 1800)
            {
                _lastPingAt = DateTime.UtcNow;
                Stats.RequestPing();
            }
        }
        else if (Stats.Current.PingMs >= 0)
        {
            Stats.ClearPing();
        }

        bool wantVisible = Settings.Enabled;
        foreach (var w in Snapshot()) w.SetEnabledVisible(wantVisible);
    }

    /// <summary>Список Wi‑Fi сетей опрашивается только пока на каком-либо мониторе открыт экран Wi‑Fi.</summary>
    private void SyncWifiService()
    {
        try { Wifi.SetActive(Windows.Any(w => w.IsShowingWifiView), Control.WifiOn); }
        catch (Exception ex) { Log.Error("Wi‑Fi: синхронизация активности", ex); }
    }

    /// <summary>Список Bluetooth-устройств опрашивается только пока на каком-либо мониторе открыт экран Bluetooth.</summary>
    private void SyncBtService()
    {
        try { Bt.SetActive(Windows.Any(w => w.IsShowingBtView), Control.BluetoothOn); }
        catch (Exception ex) { Log.Error("Bluetooth: синхронизация активности", ex); }
    }

    private static bool OverlapsTopZone(ForegroundInfo fg, MonitorInfo mon)
    {
        // Зона обычной пилюли в верхнем центре монитора: 440 DIP шириной (запас 228 DIP на сторону),
        // высота с тенью — 60 DIP.
        int half = (int)Math.Round(228 * mon.Scale);
        int topH = (int)Math.Round(60 * mon.Scale);
        int cx = mon.CenterX;
        int top = mon.BoundsPx.Top;
        return fg.Rect.Left < cx + half && fg.Rect.Right > cx - half
            && fg.Rect.Top < top + topH && fg.Rect.Bottom > top;
    }

    // ---------------- Алерты ----------------

    private void OnNotificationReceived(AlertItem a)
    {
        if (!Settings.Enabled || !Settings.ShowNotifications || Settings.DoNotDisturb) return;
        a.Eyebrow = string.IsNullOrWhiteSpace(a.AppName) ? "Уведомление" : a.AppName;
        if (a.Title.Length > 120) a.Title = a.Title.Substring(0, 119) + "…";
        if (a.Body.Length > 320) a.Body = a.Body.Substring(0, 319) + "…";

        bool translateBody = Settings.TranslateNotifications && !string.IsNullOrWhiteSpace(a.Body) && TranslationService.NeedsTranslation(a.Body);
        bool translateTitle = Settings.TranslateNotifications && string.IsNullOrWhiteSpace(a.Body) && TranslationService.NeedsTranslation(a.Title);
        if (!translateBody && !translateTitle)
        {
            EnqueueAlert(a);
            return;
        }
        a.TranslationPending = true;
        EnqueueAlert(a);
        _ = TranslateAlertAsync(a, translateBody);
    }

    private async Task TranslateAlertAsync(AlertItem a, bool translateBody)
    {
        try
        {
            var source = translateBody ? a.Body : a.Title;
            var res = await Translation.TranslateAsync(source);
            if (res.Ok && !string.IsNullOrWhiteSpace(res.Translated))
            {
                if (translateBody) a.TranslatedBody = res.Translated; else a.TranslatedTitle = res.Translated;
                a.SourceLang = res.SourceLang;
                a.Provider = res.Provider;
            }
        }
        catch (Exception ex) { Log.Error("Перевод уведомления", ex); }
        a.TranslationPending = false;
        foreach (var w in Snapshot()) w.OnAlertUpdated(a);
    }

    private int _clipboardTranslationGen;

    private void OnForeignClipboardText(string text)
    {
        // Перевод из буфера — такой же алерт, поэтому подчиняется режиму «Не беспокоить» и выключенному острову.
        if (_exiting || !Settings.Enabled || !Settings.TranslateClipboard || Settings.DoNotDisturb)
        {
            _clipboardTranslationGen++;
            return;
        }
        int gen = ++_clipboardTranslationGen;
        _ = TranslateClipboardAsync(text, gen);
    }

    private async Task TranslateClipboardAsync(string text, int gen)
    {
        try
        {
            var res = await Translation.TranslateAsync(text);
            // Пока шёл перевод, могли скопировать другой текст, включить DND, отключить перевод или закрыть приложение.
            if (gen != _clipboardTranslationGen) return;
            if (_exiting || !Settings.Enabled || !Settings.TranslateClipboard || Settings.DoNotDisturb) return;
            if (!res.Ok || string.IsNullOrWhiteSpace(res.Translated)) return;
            string lang = TranslationService.LangUpper(res.SourceLang);
            if (string.IsNullOrEmpty(lang)) lang = "EN";
            var a = new AlertItem
            {
                Kind = AlertKind.ClipboardTranslation,
                Eyebrow = $"Перевод · {lang} → RU",
                Title = "Перевод",
                Body = res.Original,
                TranslatedText = res.Translated,
                TranslatedBody = res.Translated,
                SourceLang = res.SourceLang,
                Provider = res.Provider,
                Time = DateTime.Now,
            };
            ShowTranslationAlert(a);
        }
        catch (Exception ex) { Log.Error("Перевод из буфера", ex); }
    }

    private void ShowTranslationAlert(AlertItem a)
    {
        // перевод из буфера показываем сразу карточкой и вытесняем текущий алерт
        CurrentAlert = a;
        _alertUntil = DateTime.UtcNow.AddSeconds(14);
        EnsureAlertTimer();
        AlertChangedAll();
        foreach (var w in Snapshot()) w.ExpandAlertCard(a, sticky: true, autoCloseSeconds: 12.0);
    }

    private void OnTimerFinished()
    {
        if (Settings.Sound) PlaySound();
        var a = new AlertItem
        {
            Kind = AlertKind.TimerDone,
            Eyebrow = "Таймер",
            Title = "Время вышло",
            Body = $"Таймер на {TimerService.FormatDurationLabel(Timers.TimerDurationMs)} завершён",
            Time = DateTime.Now,
        };
        EnqueueAlert(a);
    }

    private void OnReminderDue(ReminderItem r)
    {
        if (Settings.Sound) PlaySound();
        var a = new AlertItem
        {
            Kind = AlertKind.ReminderDue,
            Eyebrow = "Напоминание",
            Title = "Напоминание",
            Body = r.Text,
            ReminderId = r.Id,
            Time = DateTime.Now,
        };
        EnqueueAlert(a);
    }

    private static void PlaySound()
    {
        try { System.Media.SystemSounds.Asterisk.Play(); } catch { }
    }

    /// <summary>Таймер алертов (150 мс) работает только пока есть активный алерт или очередь; в покое остановлен.</summary>
    private void EnsureAlertTimer()
    {
        if (_alertTimer == null) return;
        bool need = CurrentAlert != null || _alertQueue.Count > 0;
        try
        {
            if (need && !_alertTimer.IsEnabled) _alertTimer.Start();
            else if (!need && _alertTimer.IsEnabled) _alertTimer.Stop();
        }
        catch (Exception ex) { Log.Error("Таймер алертов", ex); }
    }

    private void EnqueueAlert(AlertItem a)
    {
        _alertQueue.Enqueue(a);
        if (CurrentAlert == null) PresentNextAlert();
        else EnsureAlertTimer();
    }

    private void PresentNextAlert()
    {
        if (CurrentAlert != null || _alertQueue.Count == 0) return;
        var a = _alertQueue.Dequeue();
        CurrentAlert = a;
        double secs = a.Kind == AlertKind.Notification ? 5.5 : 7.5;
        _alertUntil = DateTime.UtcNow.AddSeconds(secs);
        EnsureAlertTimer();
        AlertChangedAll();
    }

    public void DismissAlert(AlertItem a)
    {
        if (!ReferenceEquals(CurrentAlert, a)) return;
        CurrentAlert = null;
        _alertUntil = DateTime.MaxValue;
        _nextQueueAt = DateTime.UtcNow.AddMilliseconds(280);
        EnsureAlertTimer();
        if (_alertQueue.Count == 0) _nextQueueAt = DateTime.MinValue;
        AlertChangedAll();
    }

    private void AlertChangedAll()
    {
        foreach (var w in Snapshot()) w.OnAlertChanged();
    }

    private void AlertTick()
    {
        var now = DateTime.UtcNow;
        if (CurrentAlert != null)
        {
            bool cardShown = Windows.Any(w => w.IsShowingActiveAlertCard);
            if (cardShown) _alertUntil = now.AddSeconds(3);
            if (now >= _alertUntil) DismissAlert(CurrentAlert);
        }
        else if (_alertQueue.Count > 0)
        {
            if (now >= _nextQueueAt) PresentNextAlert();
        }
        else
        {
            _nextQueueAt = DateTime.MinValue;
            EnsureAlertTimer();
        }
    }

    // ---------------- Настройки ----------------

    public void UpdateSettings(Action<AppSettings> mutate, SettingsChangeKind kind)
    {
        mutate(Settings);
        SaveSettings();
        if (!Settings.Enabled || !Settings.TranslateClipboard || Settings.DoNotDisturb)
            _clipboardTranslationGen++;
        switch (kind)
        {
            case SettingsChangeKind.Theme:
                Theme = ThemeRuntime.Resolve(Settings);
                ThemeBridge.Publish(Theme);
                foreach (var w in Snapshot()) w.ApplyTheme();
                break;
            case SettingsChangeKind.Appearance:
                Theme = ThemeRuntime.Resolve(Settings);
                ThemeBridge.Publish(Theme);
                foreach (var w in Snapshot()) w.OnAppearanceChanged();
                break;
            case SettingsChangeKind.Monitors:
                RebuildWindows();
                break;
            default:
                foreach (var w in Snapshot()) w.OnBehaviorChanged();
                CheckForeground();
                break;
        }
    }

    // «Не беспокоить»: убираем уведомления и переводы из буфера (текущие и в очереди),
    // но не трогаем таймер и напоминания — их пользователь запустил сам.
    private void PurgeTransientAlerts()
    {
        _clipboardTranslationGen++;
        var keep = new List<AlertItem>();
        while (_alertQueue.Count > 0)
        {
            var q = _alertQueue.Dequeue();
            if (q.Kind != AlertKind.Notification && q.Kind != AlertKind.ClipboardTranslation) keep.Add(q);
        }
        foreach (var q in keep) _alertQueue.Enqueue(q);
        if (CurrentAlert != null && (CurrentAlert.Kind == AlertKind.Notification || CurrentAlert.Kind == AlertKind.ClipboardTranslation))
            DismissAlert(CurrentAlert);
    }

    public void SetDnd(bool enabled)
    {
        if (Settings.DoNotDisturb == enabled) return;
        Settings.DoNotDisturb = enabled;
        SaveSettings();
        if (enabled) PurgeTransientAlerts();
        foreach (var w in Snapshot()) w.OnControlUpdated();
    }

    /// <summary>
    /// Офисный (тихий) режим: не беспокоить, без всплывающих уведомлений, звука и переводов из буфера,
    /// без раскрытия по наведению. При выключении возвращает прежние настройки.
    /// </summary>
    public void SetOfficeMode(bool enabled)
    {
        if (Settings.OfficeMode == enabled) return;
        Settings.OfficeMode = enabled;
        bool wantDnd;
        if (enabled)
        {
            _officePrevValid = true;
            _officePrevNotifications = Settings.ShowNotifications;
            _officePrevTranslateNotifications = Settings.TranslateNotifications;
            _officePrevTranslateClipboard = Settings.TranslateClipboard;
            _officePrevSound = Settings.Sound;
            _officePrevDnd = Settings.DoNotDisturb;
            _officePrevHover = Settings.HoverToExpand;
            Settings.ShowNotifications = false;
            Settings.TranslateNotifications = false;
            Settings.TranslateClipboard = false;
            Settings.Sound = false;
            Settings.HoverToExpand = false;
            Settings.AdaptiveCompact = true;
            wantDnd = true;
        }
        else
        {
            if (_officePrevValid)
            {
                Settings.ShowNotifications = _officePrevNotifications;
                Settings.TranslateNotifications = _officePrevTranslateNotifications;
                Settings.TranslateClipboard = _officePrevTranslateClipboard;
                Settings.Sound = _officePrevSound;
                Settings.HoverToExpand = _officePrevHover;
                wantDnd = _officePrevDnd;
            }
            else
            {
                Settings.ShowNotifications = true;
                Settings.TranslateNotifications = true;
                Settings.TranslateClipboard = true;
                Settings.Sound = true;
                Settings.HoverToExpand = false;
                wantDnd = false;
            }
            _officePrevValid = false;
        }
        Settings.DoNotDisturb = wantDnd;
        if (enabled || wantDnd) PurgeTransientAlerts();
        else _clipboardTranslationGen++;
        SaveSettings();
        foreach (var w in Snapshot()) { w.OnBehaviorChanged(); w.OnControlUpdated(); }
        CheckForeground();
    }

    public void SetBgOpacityLive(double v)
    {
        Settings.BgOpacity = Math.Clamp(v, 0.45, 1.0);
        Theme = ThemeRuntime.Resolve(Settings);
        ThemeBridge.Publish(Theme);
        foreach (var w in Snapshot()) w.OnAppearanceChanged(false);
    }

    public void SetScaleLive(double v)
    {
        Settings.Scale = Math.Clamp(v, 0.8, 1.2);
        foreach (var w in Snapshot()) w.OnAppearanceChanged(false);
    }

    public void SaveSettings()
    {
        Storage.Save(Storage.SettingsPath, Settings);
        if (_autoStartMenuItem != null) _autoStartMenuItem.Checked = Settings.StartWithWindows;
        if (_dndMenuItem != null) _dndMenuItem.Checked = Settings.DoNotDisturb;
        if (_hoverMenuItem != null) _hoverMenuItem.Checked = Settings.HoverToExpand;
        if (_officeMenuItem != null) _officeMenuItem.Checked = Settings.OfficeMode;
        SyncNotificationPolling();
    }

    /// <summary>Опрос журнала уведомлений нужен только когда уведомления включены и не действует «Не беспокоить».</summary>
    private void SyncNotificationPolling()
    {
        try { Notifications.SetActive(!_exiting && Settings.Enabled && Settings.ShowNotifications && !Settings.DoNotDisturb); }
        catch (Exception ex) { Log.Error("Журнал уведомлений: синхронизация активности", ex); }
    }

    public void SetStartWithWindows(bool enabled)
    {
        Settings.StartWithWindows = enabled;
        StartupManager.SetEnabled(enabled);
        SaveSettings();
        foreach (var w in Snapshot()) w.OnBehaviorChanged();
    }

    // ---------------- Трей и выход ----------------

    private void SetupTray()
    {
        try
        {
            _trayIcon = LoadTrayIcon();
            _tray = new WF.NotifyIcon { Text = "Top Island", Visible = true, Icon = _trayIcon };
            var menu = new WF.ContextMenuStrip();
            menu.Items.Add("Открыть настройки", null, (_, _) => OpenDesign());
            menu.Items.Add("Показать / скрыть остров", null, (_, _) =>
            {
                Settings.Enabled = !Settings.Enabled;
                SaveSettings();
                foreach (var w in Snapshot()) w.SetEnabledVisible(Settings.Enabled);
            });
            _autoStartMenuItem = new WF.ToolStripMenuItem("Автозапуск") { Checked = Settings.StartWithWindows };
            _autoStartMenuItem.Click += (_, _) => SetStartWithWindows(!Settings.StartWithWindows);
            menu.Items.Add(_autoStartMenuItem);
            menu.Items.Add(new WF.ToolStripSeparator());
            _officeMenuItem = new WF.ToolStripMenuItem("Офисный режим (тихий)") { Checked = Settings.OfficeMode };
            _officeMenuItem.Click += (_, _) => SetOfficeMode(!Settings.OfficeMode);
            menu.Items.Add(_officeMenuItem);
            _dndMenuItem = new WF.ToolStripMenuItem("Не беспокоить") { Checked = Settings.DoNotDisturb };
            _dndMenuItem.Click += (_, _) => SetDnd(!Settings.DoNotDisturb);
            menu.Items.Add(_dndMenuItem);
            _hoverMenuItem = new WF.ToolStripMenuItem("Раскрывать при наведении") { Checked = Settings.HoverToExpand };
            _hoverMenuItem.Click += (_, _) => UpdateSettings(x => x.HoverToExpand = !x.HoverToExpand, SettingsChangeKind.Behavior);
            menu.Items.Add(_hoverMenuItem);
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add("Выход", null, (_, _) => ExitApp());
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (_, _) => OpenDesign();
        }
        catch (Exception ex) { Log.Error("Трей", ex); }
    }

    private static System.Drawing.Icon LoadTrayIcon()
    {
        try
        {
            var p = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(p))
            {
                var ic = System.Drawing.Icon.ExtractAssociatedIcon(p);
                if (ic != null) return ic;
            }
        }
        catch { }
        try
        {
            using var bmp = new System.Drawing.Bitmap(32, 32);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(System.Drawing.Color.Transparent);
                using var bg = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 20, 20, 24));
                g.FillEllipse(bg, 1, 6, 30, 20);
                using var acc = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 255, 106, 92));
                g.FillEllipse(acc, 18, 11, 9, 9);
                using var wb = new System.Drawing.SolidBrush(System.Drawing.Color.White);
                g.FillEllipse(wb, 6, 11, 9, 9);
            }
            IntPtr hIcon = IntPtr.Zero;
            try
            {
                hIcon = bmp.GetHicon();
                using var tmp = System.Drawing.Icon.FromHandle(hIcon);
                return (System.Drawing.Icon)tmp.Clone();
            }
            finally
            {
                // Icon.FromHandle не владеет HICON — освобождаем его сами, иначе утечка GDI-объекта.
                if (hIcon != IntPtr.Zero) DestroyIcon(hIcon);
            }
        }
        catch
        {
            return System.Drawing.SystemIcons.Application;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public void OpenDesign()
    {
        if (!Settings.Enabled)
        {
            Settings.Enabled = true;
            SaveSettings();
            foreach (var win in Snapshot()) win.SetEnabledVisible(true);
        }
        var w = Windows.FirstOrDefault(x => x.Monitor.IsPrimary) ?? Windows.FirstOrDefault();
        w?.OpenDesign();
    }

    public void SetEnabledVisible(bool enabled)
    {
        Settings.Enabled = enabled;
        SaveSettings();
        foreach (var win in Snapshot()) win.SetEnabledVisible(enabled);
    }

    public void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        try { SaveSettings(); } catch { }
        try { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; } } catch { }
        try { _trayIcon?.Dispose(); _trayIcon = null; } catch { }
        foreach (var w in Snapshot()) w.CloseQuietly();
        try { _wpfApp.Shutdown(); } catch { }
    }

    public bool IsExiting => _exiting;

    /// <summary>Курсор сейчас на карточке активного алерта в другом окне (нужно для автозакрытия на нескольких мониторах).</summary>
    public bool AnyAlertCardHovered(IslandWindow except)
        => Windows.Any(w => !ReferenceEquals(w, except) && w.IsHoveringActiveAlertCard);

    public void Dispose()
    {
        _exiting = true;
        UnhookSystemEvents();
        try { _displayDebounce?.Stop(); } catch { }
        try { _modeTimer?.Stop(); } catch { }
        try { _alertTimer?.Stop(); } catch { }
        try { _tray?.Dispose(); } catch { }
        try { _trayIcon?.Dispose(); _trayIcon = null; } catch { }
        try { Weather.Dispose(); } catch { }
        try { Stats.Dispose(); } catch { }
        try { Media.Dispose(); } catch { }
        try { Translation.Dispose(); } catch { }
        try { Notifications.Dispose(); } catch { }
        try { _toastSuppressor?.Dispose(); } catch { }
        try { Clipboard.Dispose(); } catch { }
        try { Timers.Dispose(); } catch { }
        try { Control.Dispose(); } catch { }
        try { Wifi.Dispose(); } catch { }
        try { Bt.Dispose(); } catch { }
        try { Ccu.Dispose(); } catch { }
    }
}
