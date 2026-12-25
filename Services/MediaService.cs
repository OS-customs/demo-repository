using System;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Media;
using Windows.Media.Control;

namespace TopIsland.Services;

public sealed class MediaService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly AudioService _audio;
    private DispatcherTimer? _timer;
    private DispatcherTimer? _debounce;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private GlobalSystemMediaTransportControlsSession? _eventsSession;
    private bool _polling;
    private bool _pollAgain;
    private string _lastArtKey = "";
    private ImageSource? _art;
    private string _lastSig = "";
    private string _foregroundExe = "";
    private string _suppressedAppId = "";
    private DateTime _lastInitTry = DateTime.MinValue;
    private DateTime _lastPollAt = DateTime.MinValue;
    private int _eventPollQueued;
    private bool _disposed;

    // Якорь позиции воспроизведения: некоторые плееры (Chrome/YouTube и др.) отдают в SMTC
    // Position редко или не обновляют его вовсе, пока видео реально идёт. Поэтому запоминаем
    // момент, когда позиция действительно изменилась (или началось воспроизведение), и
    // экстраполируем время от него, а не от времени последнего опроса.
    private string _timelineKey = "";
    private TimeSpan _lastRawPos = TimeSpan.MinValue;
    private bool _timelineWasPlaying;
    private TimeSpan _anchorPos;
    private DateTime _anchorAt = DateTime.MinValue;

    public MediaSnapshot Current { get; private set; } = new();
    public event Action? Updated;
    public event Action? TrackChanged;

    public MediaService(Dispatcher dispatcher, AudioService audio)
    {
        _dispatcher = dispatcher;
        _audio = audio;
    }

    /// <summary>
    /// Имя exe приложения на переднем плане (обновляет AppController при смене активного окна).
    /// Нужно только для правила: видео/музыка на паузе из другого приложения в острове не показывается.
    /// </summary>
    public void SetForegroundExe(string? exe)
    {
        string norm = NormalizeExe(exe);
        if (string.Equals(norm, _foregroundExe, StringComparison.OrdinalIgnoreCase)) return;
        _foregroundExe = norm;
        // До Start() таймер ещё не создан: просто запоминаем окно, первый опрос сделает Start().
        if (_disposed || _timer == null) return;
        if (_dispatcher.CheckAccess()) _ = PollAsync();
        else _dispatcher.BeginInvoke(new Action(() => _ = PollAsync()));
    }

    private static string NormalizeExe(string? exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return "";
        try { return System.IO.Path.GetFileName(exe.Trim()).ToLowerInvariant(); }
        catch { return exe.Trim().ToLowerInvariant(); }
    }

    public void Start()
    {
        // События SMTC дают мгновенную реакцию на паузу/переключение/перемотку; таймер — лишь
        // редкая страховка (раз в 3 с без медиа, раз в 1,5 с при активной сессии).
        _timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromMilliseconds(3000) };
        _timer.Tick += async (_, _) => await PollAsync();
        _timer.Start();
        _debounce = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromMilliseconds(110) };
        _debounce.Tick += async (_, _) => await OnEventDebounceAsync();
        _ = PollAsync();
    }

    private async Task OnEventDebounceAsync()
    {
        if (_disposed) { _debounce?.Stop(); return; }
        // Не чаще двух опросов в секунду, даже если плеер часто шлёт события таймлайна.
        if ((DateTime.UtcNow - _lastPollAt).TotalMilliseconds < 500)
        {
            if (_debounce != null) { _debounce.Stop(); _debounce.Start(); }
            return;
        }
        _debounce?.Stop();
        await PollAsync();
    }

    private void ScheduleEventPoll()
    {
        if (_disposed) return;
        if (System.Threading.Interlocked.Exchange(ref _eventPollQueued, 1) == 1) return;
        try
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                System.Threading.Interlocked.Exchange(ref _eventPollQueued, 0);
                if (_disposed || _debounce == null) return;
                _debounce.Stop();
                _debounce.Start();
            }), DispatcherPriority.Background);
        }
        catch { System.Threading.Interlocked.Exchange(ref _eventPollQueued, 0); }
    }

    private void OnManagerSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args) => ScheduleEventPoll();
    private void OnManagerCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args) => ScheduleEventPoll();
    private void OnSessionPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) => ScheduleEventPoll();
    private void OnSessionMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) => ScheduleEventPoll();
    private void OnSessionTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) => ScheduleEventPoll();

    private void HookSession(GlobalSystemMediaTransportControlsSession s)
    {
        if (ReferenceEquals(_eventsSession, s)) return;
        UnhookSession();
        _eventsSession = s;
        try
        {
            s.PlaybackInfoChanged += OnSessionPlaybackInfoChanged;
            s.MediaPropertiesChanged += OnSessionMediaPropertiesChanged;
            s.TimelinePropertiesChanged += OnSessionTimelinePropertiesChanged;
        }
        catch { }
    }

    private void UnhookSession()
    {
        var s = _eventsSession;
        _eventsSession = null;
        if (s == null) return;
        try { s.PlaybackInfoChanged -= OnSessionPlaybackInfoChanged; } catch { }
        try { s.MediaPropertiesChanged -= OnSessionMediaPropertiesChanged; } catch { }
        try { s.TimelinePropertiesChanged -= OnSessionTimelinePropertiesChanged; } catch { }
    }

    private async Task EnsureManagerAsync()
    {
        if (_manager != null) return;
        if ((DateTime.UtcNow - _lastInitTry).TotalSeconds < 8) return;
        _lastInitTry = DateTime.UtcNow;
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager = mgr;
            try
            {
                mgr.SessionsChanged += OnManagerSessionsChanged;
                mgr.CurrentSessionChanged += OnManagerCurrentSessionChanged;
            }
            catch { }
            Log.Info("SMTC инициализирован");
        }
        catch (Exception ex)
        {
            Log.Error("SMTC: инициализация", ex);
        }
    }

    private async Task PollAsync()
    {
        if (_disposed) return;
        if (_polling) { _pollAgain = true; return; }
        _polling = true;
        _lastPollAt = DateTime.UtcNow;
        try
        {
            await EnsureManagerAsync();
            if (_manager != null) await RefreshAsync();
        }
        catch (Exception ex)
        {
            Log.Error("SMTC: опрос", ex);
        }
        finally
        {
            _polling = false;
        }
        // Пока шёл опрос, могла смениться активная сессия или приложение на переднем плане —
        // повторяем сразу, без ожидания таймера, чтобы состояние не отставало на 1,5–3 с.
        if (_pollAgain && !_disposed)
        {
            _pollAgain = false;
            await PollAsync();
        }
    }

    private async Task RefreshAsync()
    {
        var mgr = _manager!;
        GlobalSystemMediaTransportControlsSession? session = null;
        try
        {
            var list = mgr.GetSessions();
            GlobalSystemMediaTransportControlsSession? active = null, current = null, foregroundPaused = null;
            try { current = mgr.GetCurrentSession(); } catch { }
            foreach (var s in list)
            {
                try
                {
                    var st = s.GetPlaybackInfo().PlaybackStatus;
                    if (st == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                        || st == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing
                        || st == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Opened)
                    {
                        active = s;
                        break;
                    }
                }
                catch { }
            }
            // На паузе сессия текущего приложения важнее системной «текущей»: если в фоне
            // осталась пауза другого плеера, при возврате в своё приложение покажем именно его.
            if (active == null && !string.IsNullOrEmpty(_foregroundExe))
            {
                foreach (var s in list)
                {
                    try
                    {
                        if (MediaAppMatcher.Matches(s.SourceAppUserModelId, _foregroundExe))
                        {
                            foregroundPaused = s;
                            break;
                        }
                    }
                    catch { }
                }
            }
            session = active ?? foregroundPaused ?? current ?? (list.Count > 0 ? list[0] : null);
        }
        catch { }

        if (session == null)
        {
            UnhookSession();
            // Якорь позиции не сбрасываем: если сессия на мгновение пропала из списка SMTC
            // (плеер ещё играет), после возврата время продолжится с того же места.
            if (Current.HasMedia)
            {
                _session = null;
                _lastArtKey = "";
                _art = null;
                _lastSig = "";
                Current = new MediaSnapshot { IsMuted = _audio.IsMuted, Volume = _audio.Volume };
                FireChanged(trackChanged: true);
            }
            if (_timer != null && _timer.Interval != TimeSpan.FromMilliseconds(3000))
                _timer.Interval = TimeSpan.FromMilliseconds(3000);
            return;
        }

        _session = session;
        HookSession(session);
        string appId = "";
        try { appId = session.SourceAppUserModelId ?? ""; } catch { }

        bool isPlaying = false, canNext = false, canPrev = false, shuffle = false;
        int repeat = 0;
        GlobalSystemMediaTransportControlsSessionPlaybackStatus status = default;
        try
        {
            var pb = session.GetPlaybackInfo();
            status = pb.PlaybackStatus;
            isPlaying = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            canNext = pb.Controls.IsNextEnabled;
            canPrev = pb.Controls.IsPreviousEnabled;
            shuffle = pb.IsShuffleActive == true;
            try { repeat = Convert.ToInt32(pb.AutoRepeatMode); } catch { repeat = 0; }
        }
        catch { }

        // «Изменяется» (буферизация/перемотка) и «открыто» — ещё не пауза: в фоне не скрываем,
        // чтобы пилюля играющего видео не мигала при буферизации.
        bool explicitlyInactive = status != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
            && status != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing
            && status != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Opened;

        // Видео/музыка на паузе (или остановлено), а пользователь в другом приложении:
        // остров не должен на такую сессию реагировать — ни медиа-пилюлей, ни плеером на главной.
        // Сессию оставляем подключённой к событиям, чтобы она сразу вернулась после переключения
        // обратно в это приложение или возобновления воспроизведения.
        if (explicitlyInactive && !MediaAppMatcher.Matches(appId, _foregroundExe))
        {
            if (_suppressedAppId != appId)
            {
                _suppressedAppId = appId;
                Log.Info($"SMTC: пауза не показывается — активно другое приложение ({FriendlyAppName(appId)}; окно: {(_foregroundExe.Length > 0 ? _foregroundExe : "рабочий стол")})");
            }
            _lastArtKey = "";
            _art = null;
            _lastSig = "";
            // Якорь позиции сбрасываем: после возврата в приложение отсчёт начнётся заново от Position.
            _timelineKey = "";
            _lastRawPos = TimeSpan.MinValue;
            _timelineWasPlaying = false;
            _anchorPos = TimeSpan.Zero;
            _anchorAt = DateTime.MinValue;
            if (_timer != null && _timer.Interval != TimeSpan.FromMilliseconds(3000))
                _timer.Interval = TimeSpan.FromMilliseconds(3000);
            if (Current.HasMedia)
            {
                Current = new MediaSnapshot { IsMuted = _audio.IsMuted, Volume = _audio.Volume };
                FireChanged(trackChanged: true);
            }
            return;
        }

        if (_suppressedAppId.Length > 0)
        {
            Log.Info($"SMTC: сессия снова показывается ({FriendlyAppName(appId)}; окно: {(_foregroundExe.Length > 0 ? _foregroundExe : "—")})");
            _suppressedAppId = "";
        }
        if (_timer != null && _timer.Interval != TimeSpan.FromMilliseconds(1500))
            _timer.Interval = TimeSpan.FromMilliseconds(1500);

        string title = "", artist = "", album = "";
        try
        {
            var props = await session.TryGetMediaPropertiesAsync();
            if (props != null)
            {
                title = (props.Title ?? "").Trim();
                artist = (props.Artist ?? "").Trim();
                album = (props.AlbumTitle ?? "").Trim();
            }
        }
        catch { }

        string key = appId + "|" + title + "|" + artist + "|" + album;

        TimeSpan position = TimeSpan.Zero, duration = TimeSpan.Zero;
        DateTime timelineUpdated = DateTime.MinValue;
        try
        {
            var tl = session.GetTimelineProperties();
            duration = tl.EndTime - tl.StartTime;
            if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
            position = tl.Position - tl.StartTime;
            if (position < TimeSpan.Zero) position = TimeSpan.Zero;
            if (duration > TimeSpan.Zero && position > duration) position = duration;
            try
            {
                // Время, когда сам плеер последний раз обновил Position (если он его заполняет).
                var lu = tl.LastUpdatedTime;
                if (lu.Year > 2000) timelineUpdated = lu.LocalDateTime;
            }
            catch { timelineUpdated = DateTime.MinValue; }
        }
        catch { }

        // ---- якорь позиции: не сбрасываем время отсчёта на каждом опросе ----
        {
            DateTime nowLocal = DateTime.Now;
            bool keyChanged = key != _timelineKey;
            bool posChanged = _lastRawPos == TimeSpan.MinValue || Math.Abs((position - _lastRawPos).TotalSeconds) >= 0.2;
            bool resumed = isPlaying && !_timelineWasPlaying;
            // LastUpdatedTime — момент, к которому относится Position. Если плеер его заполняет,
            // позиция сейчас = Position + (сейчас − LastUpdatedTime), даже если сам Position
            // давно не менялся (Chrome/YouTube обновляют его редко). Берём его, если он не из
            // будущего и не противоречит длительности (истёкшие часы/мусор от плеера отсекаем).
            bool validUpdated = timelineUpdated != DateTime.MinValue
                && timelineUpdated <= nowLocal.AddSeconds(2)
                && (nowLocal - timelineUpdated).TotalSeconds <= 12 * 3600
                && (duration <= TimeSpan.Zero || (nowLocal - timelineUpdated).TotalSeconds <= duration.TotalSeconds + 300);
            DateTime anchorAt = validUpdated ? timelineUpdated : nowLocal;

            if (keyChanged || !isPlaying || posChanged || resumed || _anchorAt == DateTime.MinValue)
            {
                _anchorPos = position;
                _anchorAt = anchorAt;
            }
            else
            {
                // Position не изменился, но плеер мог прислать более свежий LastUpdatedTime —
                // уточняем якорь, не теряя уже накопленное время.
                double drift = (anchorAt - _anchorAt).TotalSeconds;
                if (validUpdated && Math.Abs(drift) >= 0.5 && Math.Abs(drift) <= 3.0)
                {
                    _anchorAt = anchorAt;
                }
            }
            // Иначе (играет, трек тот же, Position не поменялся) якорь сохраняем —
            // интерфейс сам прибавляет прошедшее с _anchorAt время и цифры «идут».

            _timelineKey = key;
            _lastRawPos = position;
            _timelineWasPlaying = isPlaying;

            position = _anchorPos;
            // SampledAt ниже = _anchorAt
        }

        if (key != _lastArtKey)
        {
            ImageSource? loaded = null;
            try
            {
                var props2 = await session.TryGetMediaPropertiesAsync();
                loaded = await ImageUtil.LoadAsync(props2?.Thumbnail);
            }
            catch { }
            _art = loaded;
            _lastArtKey = key;
        }

        var snap = new MediaSnapshot
        {
            HasMedia = true,
            Title = title,
            Artist = artist,
            Album = album,
            AppId = appId,
            AppName = FriendlyAppName(appId),
            IsPlaying = isPlaying,
            Position = position,
            Duration = duration,
            CanNext = canNext,
            CanPrev = canPrev,
            Shuffle = shuffle,
            RepeatMode = repeat,
            Art = _art,
            ArtKey = key,
            IsMuted = _audio.IsMuted,
            Volume = _audio.Volume,
            SampledAt = _anchorAt == DateTime.MinValue ? DateTime.Now : _anchorAt,
        };

        string sig = $"1|{key}|{isPlaying}|{shuffle}|{repeat}|{canNext}|{canPrev}|{(_art != null)}|{snap.IsMuted}";
        bool trackChanged = sig != _lastSig;
        _lastSig = sig;
        Current = snap;
        FireChanged(trackChanged);
    }

    private void FireChanged(bool trackChanged)
    {
        void Fire()
        {
            if (trackChanged) TrackChanged?.Invoke();
            Updated?.Invoke();
        }
        if (_dispatcher.CheckAccess()) Fire();
        else _dispatcher.BeginInvoke(new Action(Fire));
    }

    private async Task RunAsync(Func<GlobalSystemMediaTransportControlsSession, Task> action)
    {
        var s = _session;
        if (s == null) return;
        try { await action(s); }
        catch (Exception ex) { Log.Error("SMTC: команда", ex); }
        await Task.Delay(140);
        await PollAsync();
    }

    public void TogglePlayPause()
    {
        var s = _session;
        if (s == null) return;
        _ = RunAsync(x => x.TryTogglePlayPauseAsync().AsTask());
    }

    public void Next()
    {
        var s = _session;
        if (s == null) return;
        _ = RunAsync(x => x.TrySkipNextAsync().AsTask());
    }

    public void Prev()
    {
        var s = _session;
        if (s == null) return;
        _ = RunAsync(x => x.TrySkipPreviousAsync().AsTask());
    }

    public void Seek(TimeSpan position)
    {
        long ticks = Math.Max(0, position.Ticks);
        _ = RunAsync(x => x.TryChangePlaybackPositionAsync(ticks).AsTask());
    }

    public void ToggleShuffle()
    {
        bool next = !Current.Shuffle;
        _ = RunAsync(x => x.TryChangeShuffleActiveAsync(next).AsTask());
    }

    public void CycleRepeat()
    {
        int cur = Current.RepeatMode;
        int next = cur == 0 ? 2 : cur == 2 ? 1 : 0;
        _ = RunAsync(x => x.TryChangeAutoRepeatModeAsync((MediaPlaybackAutoRepeatMode)next).AsTask());
    }

    public void ToggleMute()
    {
        _audio.ToggleMute();
        // PollAsync должен выполняться в UI-потоке (там же, где таймерный опрос), иначе два опроса
        // SMTC могут пойти одновременно и перетереть друг другу снимок состояния.
        _ = Task.Delay(120).ContinueWith(_ => _dispatcher.BeginInvoke(new Action(() => _ = PollAsync())), TaskScheduler.Default);
    }

    public static string FriendlyAppName(string? aumid)
    {
        if (string.IsNullOrEmpty(aumid)) return "Медиа";
        string a = aumid.ToLowerInvariant();
        if (a.Contains("spotify")) return "Spotify";
        if (a.Contains("yandex")) return "Яндекс Музыка";
        if (a.Contains("chrome")) return "Google Chrome";
        if (a.Contains("msedge")) return "Microsoft Edge";
        if (a.Contains("firefox")) return "Firefox";
        if (a.Contains("opera")) return "Opera";
        if (a.Contains("brave")) return "Brave";
        if (a.Contains("telegram")) return "Telegram";
        if (a.Contains("discord")) return "Discord";
        if (a.Contains("zune") || a.Contains("mediaplayer")) return "Медиаплеер";
        if (a.Contains("vlc")) return "VLC";
        if (a.Contains("aimp")) return "AIMP";
        if (a.Contains("foobar")) return "foobar2000";
        if (a.Contains("music")) return "Музыка";
        var parts = aumid.Split('!', '.');
        for (int i = parts.Length - 1; i >= 0; i--)
            if (parts[i].Length > 1) return parts[i];
        return aumid;
    }

    public void Dispose()
    {
        _disposed = true;
        try { _timer?.Stop(); } catch { }
        try { _debounce?.Stop(); } catch { }
        UnhookSession();
        if (_manager != null)
        {
            try { _manager.SessionsChanged -= OnManagerSessionsChanged; } catch { }
            try { _manager.CurrentSessionChanged -= OnManagerCurrentSessionChanged; } catch { }
        }
    }
}
