using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TopIsland.Services;

namespace TopIsland.UI;

public sealed partial class IslandWindow : Window
{
    private const double WinW = 660, WinH = 900, TopMargin = 6;
    public const double CardWidth = 464;

    private enum PillKind { Idle, Media, Alert, Timer, Stopwatch, Game, Compact }

    private readonly AppController _c;
    public MonitorInfo Monitor { get; }

    private IntPtr _hwnd;
    private int _winPxX, _winPxY, _winPxW, _winPxH;
    private bool _typing;
    private IntPtr _typingPrevFg;
    private bool _closed;

    private readonly Canvas _root = new();
    private readonly Border _revealStrip;
    private Grid _host = null!;
    private Border _bg = null!;
    private bool _bareCompact;
    private Grid _content = null!;
    private Grid _pillLayer = null!;
    private Grid _pillRoot = null!;
    private Grid _cardLayer = null!;
    private Grid _cardHost = null!;
    private Grid _cardInner = null!;
    private Grid _header = null!;
    private StackPanel _tabBar = null!;
    private ScrollViewer _bodyScroll = null!;
    private Grid _body = null!;

    private double _scale = 1.0;
    private double _curW = 252, _curH = 44, _curR = 22, _exp;
    private double _curTop = TopMargin;
    private double _cardMeasuredH = 420;
    private bool _measureCard = true;
    private double _curScale = 1.0;

    // state
    private IslandMode _mode = IslandMode.Normal;
    private bool _enabled = true;
    private bool _expanded;
    private bool _pinned;
    private bool _revealed;
    private bool _compactRequested;
    private bool _openedExternally;
    private int _tab;
    private AlertItem? _alertViewItem;
    private DateTime _alertShownAt;
    private double _alertAutoClose = 12.0;
    private bool _alertAutoShown;
    private bool _alertSticky;
    private PillKind _pillKind = PillKind.Idle;
    private string _pillSig = "";

    // interaction
    private bool _cursorInside;
    private DateTime _lastEnforceAt = DateTime.MinValue;

    // On-demand animation loop (запускается только на время анимации/изменения геометрии).
    private DispatcherTimer? _frameTimer;
    private bool _frameRunning;
    private long _lastFrameTicks;

    // Адаптивный таймер динамических надписей (частота зависит от того, что реально видно).
    private DispatcherTimer _dynTimer = null!;
    private DispatcherTimer _hoverTimer = null!;
    private DispatcherTimer _leaveTimer = null!;
    private DispatcherTimer _alertCloseTimer = null!;
    private DispatcherTimer _hiddenHideTimer = null!;

    private static readonly Brush ClearBrush = Brushes.Transparent;

    public IslandWindow(AppController c, MonitorInfo mon)
    {
        _c = c;
        Monitor = mon;
        _scale = Math.Clamp(c.Settings.Scale, 0.8, 1.2);
        _curScale = _scale;
        _pinned = false;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = WinW;
        Height = WinH;
        UseLayoutRounding = false;
        Title = "Top Island";

        InitTimers();

        try
        {
            Left = mon.BoundsPx.Left / Math.Max(0.5, mon.Scale) + (mon.BoundsPx.Width / Math.Max(0.5, mon.Scale) - WinW) / 2.0;
            Top = mon.BoundsPx.Top / Math.Max(0.5, mon.Scale);
        }
        catch { }

        BuildRoot();
        _revealStrip = BuildRevealStrip();
        _root.Children.Add(_revealStrip);

        // События мыши вместо постоянного опроса курсора: нулевая нагрузка в покое.
        _host.MouseEnter += (_, _) => OnHostMouseEnter();
        _host.MouseLeave += (_, _) => OnHostMouseLeave();
        _revealStrip.MouseEnter += (_, _) => RevealFromStrip();
        _root.LostMouseCapture += (_, _) =>
        {
            if (!_closed && _expanded)
                Dispatcher.BeginInvoke(new Action(() => RefreshCursorPresence(true)), DispatcherPriority.Background);
        };

        ApplyBrushes();
        // Таймер мог продолжать идти, пока приложение было перезапущено: сразу показываем его в пилюле.
        _timerEngaged = c.Timers.TimerRunning;
        UpdatePillKind(force: true);
        _curW = PillWidth(_pillKind);
        _curH = PillHeight(_pillKind);
        _curR = _curH / 2.0;
        RefreshCardBody(force: true);

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            ApplyExStyle(noActivate: true);
            PositionWindow();
        };
        Loaded += (_, _) =>
        {
            PositionWindow();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                PositionWindow();
                ApplyFrameState();
                OnFramesSettled();
            }), DispatcherPriority.Background);
        };
        ContentRendered += (_, _) => { PositionWindow(); LogWindowMetrics(); };
        LocationChanged += (_, _) => EnforceBounds();
        SizeChanged += (_, _) => EnforceBounds();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(EnforceBounds), DispatcherPriority.Background);
        Closing += (_, e) =>
        {
            if (!_closed && !_c.IsExiting) { /* allow close only from app exit */ }
            StopAllTimers();
        };
    }

    private void InitTimers()
    {
        _dynTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _dynTimer.Tick += (_, _) => OnDynTick();

        _hoverTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(160) };
        _hoverTimer.Tick += (_, _) => OnHoverTimerTick();

        _leaveTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(360) };
        _leaveTimer.Tick += (_, _) => OnLeaveTimerTick();

        _alertCloseTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(12) };
        _alertCloseTimer.Tick += (_, _) => OnAlertCloseTimerTick();

        _hiddenHideTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(450) };
        _hiddenHideTimer.Tick += (_, _) => OnHiddenHideTimerTick();
    }

    private static void StopTimer(DispatcherTimer? t)
    {
        try { if (t != null && t.IsEnabled) t.Stop(); } catch { }
    }

    private void StopAllTimers()
    {
        StopTimer(_frameTimer);
        _frameRunning = false;
        StopTimer(_dynTimer);
        StopTimer(_hoverTimer);
        StopTimer(_leaveTimer);
        StopTimer(_alertCloseTimer);
        StopTimer(_hiddenHideTimer);
    }

    // ---------------- window plumbing ----------------

    private void ApplyExStyle(bool noActivate)
    {
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            ulong ex = (ulong)NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            ex |= (ulong)(NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TOPMOST);
            ex &= ~(ulong)NativeMethods.WS_EX_TRANSPARENT;
            if (noActivate) ex |= (ulong)NativeMethods.WS_EX_NOACTIVATE;
            else ex &= ~(ulong)NativeMethods.WS_EX_NOACTIVATE;
            NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr((long)ex));
        }
        catch (Exception ex) { Log.Error("Стили окна", ex); }
    }

    private bool _enforcing;

    private void EnforceBounds()
    {
        if (_hwnd == IntPtr.Zero || _enforcing || _closed) return;
        try
        {
            if (!NativeMethods.GetWindowRect(_hwnd, out var r)) return;
            int wantW = (int)Math.Round(WinW * Monitor.Scale);
            int wantH = (int)Math.Round(WinH * Monitor.Scale);
            int wantX = Monitor.CenterX - wantW / 2;
            int wantY = Monitor.BoundsPx.Top;
            if (r.Left == wantX && r.Top == wantY && r.Right - r.Left == wantW && r.Bottom - r.Top == wantH) return;
            _enforcing = true;
            NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, wantX, wantY, wantW, wantH,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
            Log.Info($"Окно {Monitor.DeviceName}: позиция исправлена WPF ({r.Left},{r.Top},{r.Right - r.Left},{r.Bottom - r.Top}) → ({wantX},{wantY},{wantW},{wantH})");
        }
        catch (Exception ex) { Log.Error("EnforceBounds", ex); }
        finally { _enforcing = false; }
    }

    private void LogWindowMetrics()
    {
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            NativeMethods.GetWindowRect(_hwnd, out var r);
            double wpf = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            Log.Info($"Окно {Monitor.DeviceName}: bounds={Monitor.BoundsPx.Width}x{Monitor.BoundsPx.Height} scale={Monitor.Scale:0.00} dpiWin={NativeMethods.GetDpiForWindow(_hwnd)} wpf={wpf:0.00} wantPx=({_winPxX},{_winPxY},{_winPxW},{_winPxH}) realPx=({r.Left},{r.Top},{r.Right - r.Left},{r.Bottom - r.Top})");
        }
        catch (Exception ex) { Log.Error("Метрики окна", ex); }
    }

    private void PositionWindow()
    {
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            _winPxW = (int)Math.Round(WinW * Monitor.Scale);
            _winPxH = (int)Math.Round(WinH * Monitor.Scale);
            _winPxX = Monitor.CenterX - _winPxW / 2;
            _winPxY = Monitor.BoundsPx.Top;
            NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, _winPxX, _winPxY, _winPxW, _winPxH,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }
        catch (Exception ex) { Log.Error("Позиция окна", ex); }
    }

    private void BuildRoot()
    {
        _root.Width = WinW;
        _root.Height = WinH;
        _root.Background = null;
        _root.ClipToBounds = true;
        Content = _root;

        // RenderTransform вместо LayoutTransform: масштаб не участвует в measure/arrange,
        // анимация размеров не пересчитывает раскладку лишний раз.
        _host = new Grid
        {
            Width = _curW,
            Height = _curH,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            RenderTransform = new ScaleTransform(_scale, _scale),
            IsHitTestVisible = true,
        };

        // Без DropShadowEffect: в полупрозрачном layered-окне любой пиксель тени с alpha > 0
        // становится частью области захвата мыши и блокирует клики по вкладкам под островом.
        _bg = new Border
        {
            CornerRadius = new CornerRadius(_curR),
            BorderThickness = new Thickness(1),
            SnapsToDevicePixels = true,
        };

        _content = new Grid { ClipToBounds = true, Background = null };

        _pillLayer = new Grid();
        _pillRoot = new Grid { Background = ClearBrush, ClipToBounds = true };
        _pillRoot.MouseLeftButtonUp += (_, e) =>
        {
            if (!_expanded && _enabled) { ExpandDefault(); e.Handled = true; }
        };
        _pillLayer.Children.Add(_pillRoot);

        _cardLayer = new Grid { Visibility = Visibility.Collapsed, Opacity = 0, ClipToBounds = true };
        _cardHost = new Grid { Width = CardWidth, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        _cardInner = new Grid { Margin = new Thickness(22, 14, 22, 20) };
        _cardInner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _cardInner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _header = BuildHeader();
        Grid.SetRow(_header, 0);
        _cardInner.Children.Add(_header);
        _bodyScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 10, 0, 0),
            Focusable = false,
            CanContentScroll = false,
        };
        _body = new Grid();
        _bodyScroll.Content = _body;
        Grid.SetRow(_bodyScroll, 1);
        _cardInner.Children.Add(_bodyScroll);
        _cardHost.Children.Add(_cardInner);
        _cardLayer.Children.Add(_cardHost);

        _content.Children.Add(_pillLayer);
        _content.Children.Add(_cardLayer);
        _bg.Child = _content;
        _host.Children.Add(_bg);
        _root.Children.Add(_host);

        Canvas.SetLeft(_host, (WinW - _curW * _scale) / 2.0);
        Canvas.SetTop(_host, _curTop);
    }

    private Border BuildRevealStrip()
    {
        var t = _c.Theme;
        var b = new Border
        {
            Width = 148,
            Height = 4,
            CornerRadius = new CornerRadius(0, 0, 3, 3),
            Background = t.Brush(ThemeRuntime.WithAlpha(t.Accent, 0.55)),
            Cursor = Cursors.Hand,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = true,
        };
        Canvas.SetLeft(b, (WinW - 148) / 2.0);
        Canvas.SetTop(b, 0);
        b.MouseLeftButtonUp += (_, e) => { _revealed = true; RequestFrames(); e.Handled = true; };
        return b;
    }

    // ---------------- theming ----------------

    private ThemeRuntime T => _c.Theme;

    // Безопасные «set-if-changed» помощники: не дёргают перерисовку/измерение, если значение не изменилось.
    private static bool SetText(TextBlock? tb, string text)
    {
        if (tb == null || string.Equals(tb.Text, text, StringComparison.Ordinal)) return false;
        tb.Text = text;
        return true;
    }

    private static void SetFg(TextBlock? tb, Brush brush)
    {
        if (tb != null && !ReferenceEquals(tb.Foreground, brush)) tb.Foreground = brush;
    }

    private static void SetFill(System.Windows.Shapes.Shape? shape, Brush brush)
    {
        if (shape != null && !ReferenceEquals(shape.Fill, brush)) shape.Fill = brush;
    }

    private static void SetWeight(TextBlock? tb, FontWeight weight)
    {
        if (tb != null && tb.FontWeight != weight) tb.FontWeight = weight;
    }

    private static void SetOpacity(UIElement? e, double opacity)
    {
        if (e != null && Math.Abs(e.Opacity - opacity) > 0.005) e.Opacity = opacity;
    }

    private static void SetBg(Border? b, Brush brush)
    {
        if (b != null && !ReferenceEquals(b.Background, brush)) b.Background = brush;
    }

    private static void SetBorder(Border? b, Brush brush)
    {
        if (b != null && !ReferenceEquals(b.BorderBrush, brush)) b.BorderBrush = brush;
    }

    private static void SetGeo(System.Windows.Shapes.Path? p, string data)
    {
        if (p == null) return;
        var g = Icons.Geo(data);
        if (!ReferenceEquals(p.Data, g)) p.Data = g;
    }

    private void ApplyBrushes()
    {
        var t = T;
        if (_bareCompact)
        {
            // В компактном режиме фон и рамка прозрачны: клики проходят сквозь всё, кроме самого язычка.
            _bg.Background = Brushes.Transparent;
            _bg.BorderBrush = Brushes.Transparent;
        }
        else
        {
            _bg.Background = t.BgBrush;
            _bg.BorderBrush = t.BorderBrush;
        }
        _revealStrip.Background = t.Brush(ThemeRuntime.WithAlpha(t.Accent, 0.55));
    }

    private void ApplySurfaceStyle(bool bareCompact)
    {
        if (_bareCompact == bareCompact) return;
        _bareCompact = bareCompact;
        _bg.BorderThickness = new Thickness(bareCompact ? 0 : 1);
        ApplyBrushes();
    }

    private void ApplyScale()
    {
        _scale = Math.Clamp(_c.Settings.Scale, 0.8, 1.2);
        if (_host.RenderTransform is ScaleTransform st)
        {
            st.ScaleX = _scale;
            st.ScaleY = _scale;
        }
        else _host.RenderTransform = new ScaleTransform(_scale, _scale);
        QueueMeasure();
    }

    /// <summary>Помечает карточку требующей переизмерения и запускает кадры для плавного изменения высоты.</summary>
    private void QueueMeasure()
    {
        _measureCard = true;
        RequestFrames();
    }

    // ---------------- public API (from AppController) ----------------

    public bool IsShowingStatsTab => _expanded && _alertViewItem == null && _tab == 1;
    public bool IsShowingLiveStats => _expanded && _alertViewItem == null && (_tab == 0 || _tab == 1);
    public bool IsShowingWifiView => _expanded && _alertViewItem == null && _tab == (int)TabId.Control && _ctrlWifiOpen && _enabled && _visibleNow();
    public bool IsShowingBtView => _expanded && _alertViewItem == null && _tab == (int)TabId.Control && _ctrlBtOpen && _enabled && _visibleNow();
    public bool IsShowingActiveAlertCard => _expanded && _alertViewItem != null && ReferenceEquals(_alertViewItem, _c.CurrentAlert);
    public bool IsHoveringActiveAlertCard => _expanded && _cursorInside && _alertViewItem != null && ReferenceEquals(_alertViewItem, _c.CurrentAlert);
    public bool IsShowingControlTab => _expanded && _alertViewItem == null && _tab == (int)TabId.Control && _enabled && _visibleNow();
    /// <summary>Открыта карточка острова (любая вкладка): нужна живая телеметрия CCU для прямого выбора режима.</summary>
    public bool IsShowingCcuControls => _expanded && _alertViewItem == null && _enabled && _visibleNow();

    public void OnCcuUpdated()
    {
        if (!_expanded || _alertViewItem != null) return;
        if (_tab == (int)TabId.Control) UpdateControlDynamic();
        else if (_tab == (int)TabId.Home) UpdateHomePerformanceDynamic();
    }

    public void ApplyTheme()
    {
        ApplyBrushes();
        ApplyScale();
        InvalidatePillCache();
        _pillSig = "";
        UpdatePillKind(force: true);
        RefreshCardBody(force: true);
        RequestFrames();
    }

    public void OnAppearanceChanged(bool rebuild = true)
    {
        ApplyBrushes();
        ApplyScale();
        if (rebuild)
        {
            InvalidatePillCache();
            _pillSig = "";
            UpdatePillKind(force: true);
            RefreshCardBody(force: true);
        }
        else
        {
            QueueMeasure();
            UpdateHeader();
        }
        RequestFrames();
    }

    public void OnBehaviorChanged()
    {
        if (_expanded && _alertViewItem == null && _tab == 4) RefreshCardBody(force: true);
        StopTimer(_hoverTimer);
    }

    public void OnControlUpdated()
    {
        if (_expanded && _alertViewItem == null && _tab == (int)TabId.Control)
        {
            UpdateControlDynamic();
            if (_ctrlWifiOpen) UpdateWifiDynamic();
            if (_ctrlBtOpen) UpdateBtDynamic();
        }
        // верхняя пилюля показывает перенесённые из трея индикаторы (раскладка, сеть, звук, батарея)
        if (_pillKind == PillKind.Idle) UpdatePillDynamic(force: true);
    }

    /// <summary>Сменилось активное окно — мгновенно обновляем индикатор раскладки клавиатуры.</summary>
    public void OnForegroundChanged()
    {
        if (_closed) return;
        // Без force: сеть/звук/батарея обновятся по своим троттлам, на смене окна не блокируем UI.
        if (_pillKind == PillKind.Idle) UpdatePillDynamic();
    }

    /// <summary>Компактный «язычок» у верхней кромки, когда окно приложения перекрывает обычную пилюлю.</summary>
    public void SetCompact(bool compact)
    {
        compact = compact && _c.Settings.AdaptiveCompact && _mode == IslandMode.Normal;
        if (_compactRequested == compact) return;
        _compactRequested = compact;
        StopTimer(_hoverTimer);
        StopTimer(_leaveTimer);
        UpdatePillKind();
    }

    public void OnWeatherUpdated()
    {
        if (_pillKind == PillKind.Idle) UpdatePillDynamic();
        if (_expanded && _alertViewItem == null && _tab == 0) { UpdateHomeWeather(); QueueMeasure(); }
    }

    public void OnStatsUpdated()
    {
        if (_pillKind == PillKind.Game) UpdatePillDynamic();
        if (_expanded && _alertViewItem == null && (_tab == (int)TabId.Home || _tab == (int)TabId.Stats))
            UpdateCardDynamic();
    }

    public void OnMediaTrackChanged()
    {
        var prevKind = _pillKind;
        UpdatePillKind();
        // Если вид уже был Media, UpdatePillKind не перестраивал пилюлю — делаем это для новой обложки/трека.
        // При смене вида (Idle → Media) RebuildPill уже выполнен внутри UpdatePillKind.
        if (_pillKind == PillKind.Media && prevKind == PillKind.Media) { RebuildPill(); }
        if (_expanded && _alertViewItem == null && _tab == 0)
        {
            RefreshCardBody(force: true);
        }
        UpdatePillDynamic();
        ScheduleDyn();
    }

    public void OnMediaUpdated()
    {
        UpdatePillKind();
        UpdatePillDynamic();
        UpdateCardDynamic();
        if (_expanded && _alertViewItem == null && _tab == 0 && _homeArtKey != _c.Media.Current.TrackKey + "|" + _c.Media.Current.ArtKey)
            RefreshCardBody(force: true);
        ScheduleDyn();
    }

    public void OnTimersTick()
    {
        if (_closed) return;
        if (_pillKind == PillKind.Timer || _pillKind == PillKind.Stopwatch) UpdatePillDynamic();
        if (_expanded && _alertViewItem == null && _tab == (int)TabId.Timer) UpdateTimerDynamic();
    }

    public void OnTimersStateChanged()
    {
        if (_c.Timers.TimerRunning) _timerEngaged = true;
        else if (_c.Timers.TimerRemainingMs <= 1 && !_c.Timers.TimerRunning) _timerEngaged = false;
        UpdatePillKind();
        UpdatePillDynamic();
        if (_expanded && _alertViewItem == null)
        {
            if (_tab == 2) RefreshCardBody(force: true);
            else if (_tab == 3) UpdateNotesList();
            else if (_tab == 1 || _tab == 0) QueueMeasure();
        }
        ScheduleDyn();
    }

    public void OnAlertChanged()
    {
        try
        {
            var cur = _c.CurrentAlert;
            if (_alertViewItem != null && !ReferenceEquals(_alertViewItem, cur))
            {
                bool wasCard = _expanded;
                _alertViewItem = null;
                _alertAutoShown = false;
                _alertSticky = false;
                if (wasCard)
                {
                    _expanded = false;
                    _pinned = false;
                    _openedExternally = false;
                    StopTimer(_alertCloseTimer);
                    StopTimer(_leaveTimer);
                    EndTyping();
                }
                RefreshCardBody(force: true);
            }
            // В полноэкранном режиме уведомление всё равно показываем: раскрываем пилюлю на время алерта.
            if (_mode == IslandMode.Hidden)
            {
                if (cur != null) { _revealed = true; StopTimer(_hiddenHideTimer); }
                else if (!_expanded && !_cursorInside) { _revealed = false; StopTimer(_hiddenHideTimer); }
            }
            UpdatePillKind();
            UpdatePillDynamic();
            RequestFrames();
            ScheduleDyn();
        }
        catch (Exception ex) { Log.Error("Остров: смена алерта", ex); }
    }

    public void OnAlertUpdated(AlertItem a)
    {
        if (ReferenceEquals(_alertViewItem, a))
        {
            RefreshCardBody(force: true);
        }
        if (_pillKind == PillKind.Alert) UpdatePillDynamic();
    }

    public void ExpandAlertCard(AlertItem a, bool sticky, double autoCloseSeconds)
    {
        if (!_enabled) return;
        _pinned = false;
        _openedExternally = false;
        _alertViewItem = a;
        _alertShownAt = DateTime.UtcNow;
        _alertAutoClose = autoCloseSeconds <= 0 ? 12.0 : autoCloseSeconds;
        _alertAutoShown = true;
        _alertSticky = sticky;
        StopTimer(_leaveTimer);
        _expanded = true;
        _revealed = true;
        EndTyping();
        RefreshCardBody(force: true);
        MeasureCardNow();
        RequestFrames();
        ScheduleDyn();
        if (sticky)
        {
            if (_host.IsMouseOver || ComputeCursorInsideHost())
            {
                StopTimer(_alertCloseTimer);
            }
            else
            {
                ScheduleAlertClose(_alertAutoClose);
            }
        }
    }

    public void OpenDesign() => OpenTab(TabId.Design);

    public void OpenControl() { _ctrlVendorOpen = false; ResetWifiView(); ResetBtView(); ResetAudioView(); OpenTab(TabId.Control); }

    private void OpenTab(TabId tab)
    {
        if (tab != TabId.Control) { _ctrlVendorOpen = false; ResetWifiView(); ResetBtView(); ResetAudioView(); }
        _alertViewItem = null;
        _alertAutoShown = false;
        _alertSticky = false;
        if (tab == TabId.Control) { ResetWifiView(); ResetBtView(); ResetAudioView(); }
        _tab = (int)tab;
        _expanded = true;
        _revealed = true;
        // Открыто из трея/меню: не сворачиваем, пока курсор не побывает на карточке.
        _openedExternally = true;
        StopTimer(_alertCloseTimer);
        StopTimer(_leaveTimer);
        StopTimer(_hoverTimer);
        RefreshCardBody(force: true);
        MeasureCardNow();
        RequestFrames();
        ScheduleDyn();
        if (tab == TabId.Control) _ = _c.Control.RefreshAsync(forceBrightness: true);
    }

    public void SetMode(IslandMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        if (mode == IslandMode.Hidden)
        {
            // Активный алерт (уведомление, таймер, напоминание, перевод) не теряем при уходе в полноэкранный режим:
            // оставляем его пилюлю или уже раскрытую карточку видимой, пока он не будет снят.
            var cur = _c.CurrentAlert;
            bool alert = cur != null;
            bool keepAlertCard = alert && _expanded && _alertViewItem != null && ReferenceEquals(_alertViewItem, cur);
            _expanded = keepAlertCard;
            _revealed = alert;
            if (!keepAlertCard)
            {
                _alertViewItem = null;
                _alertAutoShown = false;
                _alertSticky = false;
            }
            _pinned = false;
            _openedExternally = false;
            _ctrlVendorOpen = false;
            ResetWifiView();
            ResetBtView();
            ResetAudioView();
            StopTimer(_hoverTimer);
            StopTimer(_leaveTimer);
            StopTimer(_alertCloseTimer);
            StopTimer(_hiddenHideTimer);
            EndTyping();
        }
        else
        {
            _revealed = false;
        }
        if (mode != IslandMode.Normal && _compactRequested)
        {
            _compactRequested = false;
        }
        UpdatePillKind();
        RequestFrames();
        ScheduleDyn();
        _c.NotifyIslandUiChanged();
    }

    public void SetEnabledVisible(bool enabled)
    {
        if (_enabled == enabled) return;
        _enabled = enabled;
        if (!enabled)
        {
            _expanded = false;
            _revealed = false;
            _pinned = false;
            _openedExternally = false;
            _alertViewItem = null;
            _alertAutoShown = false;
            _alertSticky = false;
            _ctrlVendorOpen = false;
            ResetWifiView();
            ResetBtView();
            ResetAudioView();
            StopTimer(_hoverTimer);
            StopTimer(_leaveTimer);
            StopTimer(_alertCloseTimer);
            StopTimer(_hiddenHideTimer);
            EndTyping();
        }
        UpdatePillKind();
        RequestFrames();
        ScheduleDyn();
        _c.NotifyIslandUiChanged();
    }

    public void CloseQuietly()
    {
        _closed = true;
        StopAllTimers();
        try { Close(); } catch { }
    }

    // ---------------- expand / collapse ----------------

    private double PillWidth(PillKind k) => k switch
    {
        PillKind.Idle => 440,
        PillKind.Media => 384,
        PillKind.Alert => 404,
        PillKind.Timer => 276,
        PillKind.Stopwatch => 290,
        PillKind.Game => 448,
        PillKind.Compact => 30,
        _ => 252,
    };

    private double PillHeight(PillKind k) => k == PillKind.Alert ? 54 : (k == PillKind.Compact ? 4 : 44);

    private PillKind ComputePillKind()
    {
        if (_c.CurrentAlert != null) return PillKind.Alert;
        // Активный таймер важнее компактного «язычка»: иначе отсчёт прятался под окном,
        // перекрывающим верхний центр, и казалось, что таймер стоит/пропал.
        if (_timerEngaged) return PillKind.Timer;
        if (_compactRequested) return PillKind.Compact;
        if (_c.Timers.StopwatchRunning || _c.Timers.StopwatchElapsedMs > 80) return PillKind.Stopwatch;
        if (_mode == IslandMode.Game) return PillKind.Game;
        if (_c.Media.Current.HasMedia) return PillKind.Media;
        return PillKind.Idle;
    }

    private void UpdatePillKind(bool force = false)
    {
        var k = ComputePillKind();
        if (!force && k == _pillKind) return;
        _pillKind = k;
        RebuildPill();
        RequestFrames();
        ScheduleDyn();
    }

    private void ExpandDefault()
    {
        if (_expanded || !_enabled) return;
        bool timerPill = _c.CurrentAlert == null && (_pillKind == PillKind.Timer || _pillKind == PillKind.Stopwatch);
        _alertViewItem = _c.CurrentAlert != null ? _c.CurrentAlert : null;
        _alertShownAt = DateTime.UtcNow;
        _alertAutoClose = 12.0;
        _alertAutoShown = false;
        _alertSticky = false;
        _openedExternally = false;
        if (timerPill)
        {
            // Клик по пилюле таймера/секундомера сразу открывает нужную вкладку, а не последнюю открытую.
            if (_tab != (int)TabId.Timer) { _ctrlVendorOpen = false; ResetWifiView(); ResetBtView(); ResetAudioView(); }
            _tab = (int)TabId.Timer;
        }
        _expanded = true;
        StopTimer(_hoverTimer);
        StopTimer(_leaveTimer);
        StopTimer(_alertCloseTimer);
        RefreshCardBody(force: true);
        MeasureCardNow();
        RequestFrames();
        ScheduleDyn();
    }

    private void Collapse(bool dismissAlert)
    {
        if (!_expanded) return;
        bool wasAuto = _alertAutoShown;
        _expanded = false;
        _pinned = false;
        _openedExternally = false;
        StopTimer(_leaveTimer);
        StopTimer(_alertCloseTimer);
        StopTimer(_hoverTimer);
        _ctrlVendorOpen = false;
        ResetWifiView();
        ResetBtView();
        ResetAudioView();
        var a = _alertViewItem;
        _alertViewItem = null;
        _alertAutoShown = false;
        _alertSticky = false;
        EndTyping();
        if (dismissAlert && a != null && ReferenceEquals(_c.CurrentAlert, a))
        {
            // Автозакрытие на одном мониторе не должно закрывать карточку, которую в этот момент читают на другом.
            if (!(wasAuto && _c.AnyAlertCardHovered(this))) _c.DismissAlert(a);
        }
        RefreshCardBody(force: true);
        RequestFrames();
        ScheduleDyn();
    }

    private void SetTab(int tab)
    {
        if (_tab == tab && _alertViewItem == null) return;
        if (tab != (int)TabId.Control) { _ctrlVendorOpen = false; ResetWifiView(); ResetBtView(); ResetAudioView(); }
        _alertViewItem = null;
        _alertAutoShown = false;
        _alertSticky = false;
        StopTimer(_alertCloseTimer);
        _tab = tab;
        RefreshCardBody(force: true);
        MeasureCardNow();
        RequestFrames();
        ScheduleDyn();
        if (tab == (int)TabId.Control) _ = _c.Control.RefreshAsync(forceBrightness: true);
    }

    // ---------------- typing / activation ----------------

    private void BeginTyping()
    {
        if (_typing || _hwnd == IntPtr.Zero) return;
        _typing = true;
        try
        {
            // запоминаем окно, которое было на переднем плане, чтобы вернуть ему фокус после ввода
            IntPtr fg = NativeMethods.GetForegroundWindow();
            _typingPrevFg = fg != IntPtr.Zero && fg != _hwnd ? fg : IntPtr.Zero;
        }
        catch { _typingPrevFg = IntPtr.Zero; }
        ApplyExStyle(noActivate: false);
        try
        {
            Activate();
            NativeMethods.SetForegroundWindow(_hwnd);
        }
        catch { }
    }

    private void EndTyping()
    {
        if (!_typing) return;
        _typing = false;
        ApplyExStyle(noActivate: true);
        try
        {
            // если остров всё ещё на переднем плане (пользователь закончил ввод кнопкой в карточке,
            // а не переключился в другое окно), возвращаем фокус приложению, с которого начинали ввод
            IntPtr prev = _typingPrevFg;
            _typingPrevFg = IntPtr.Zero;
            if (prev != IntPtr.Zero && NativeMethods.GetForegroundWindow() == _hwnd)
                NativeMethods.SetForegroundWindow(prev);
        }
        catch { }
        if (!_closed && _expanded)
            Dispatcher.BeginInvoke(new Action(() => { if (!_closed && _expanded) RefreshCursorPresence(true); }), DispatcherPriority.Background);
    }

    // ---------------- on-demand frame loop ----------------

    private static double EaseOut(double t) => 1 - Math.Pow(1 - t, 3);

    /// <summary>Запускает кадровый таймер (16 мс) только когда есть что анимировать/пересчитывать.</summary>
    private void RequestFrames()
    {
        if (_closed || !IsLoaded) return;
        if (_frameTimer == null)
        {
            _frameTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher) { Interval = TimeSpan.FromMilliseconds(16) };
            _frameTimer.Tick += (_, _) => FrameTick();
        }
        if (_frameRunning) return;
        _frameRunning = true;
        _lastFrameTicks = Stopwatch.GetTimestamp();
        _frameTimer.Start();
    }

    private void FrameTick()
    {
        if (_closed)
        {
            StopTimer(_frameTimer);
            _frameRunning = false;
            return;
        }
        try
        {
            long nowTicks = Stopwatch.GetTimestamp();
            double dt = (nowTicks - _lastFrameTicks) / (double)Stopwatch.Frequency;
            _lastFrameTicks = nowTicks;
            if (dt <= 0 || double.IsNaN(dt) || dt > 0.1) dt = 0.015;
            dt = Math.Clamp(dt, 0.008, 0.05);

            bool animating = StepGeometry(dt);
            ApplyFrameState();
            if (!animating)
            {
                StopTimer(_frameTimer);
                _frameRunning = false;
                OnFramesSettled();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Кадр острова", ex);
            StopTimer(_frameTimer);
            _frameRunning = false;
        }
    }

    /// <summary>Один шаг плавной геометрии. true — анимация ещё не завершена.</summary>
    private bool StepGeometry(double dt)
    {
        double targetExp = _expanded ? 1.0 : 0.0;
        double k = 1 - Math.Pow(1 - 0.34, dt / 0.016);
        _exp += (targetExp - _exp) * k;
        if (Math.Abs(targetExp - _exp) < 0.0035) _exp = targetExp;

        if (_expanded && _measureCard) MeasureCardNow();

        var kind = _pillKind;
        double ph = PillHeight(kind);
        double tw = _expanded ? CardWidth : PillWidth(kind);
        double th = _expanded ? _cardMeasuredH : ph;
        double targetR = _expanded ? 34 : ph / 2.0;
        double topTarget = !_expanded && kind == PillKind.Compact ? 0 : TopMargin;

        _curW += (tw - _curW) * k * 1.05;
        _curH += (th - _curH) * k * 1.05;
        _curR += (targetR - _curR) * k * 1.05;
        _curTop += (topTarget - _curTop) * k * 1.05;

        bool settled = _exp == targetExp
            && Math.Abs(_curW - tw) < 0.12
            && Math.Abs(_curH - th) < 0.12
            && Math.Abs(_curR - targetR) < 0.12
            && Math.Abs(_curTop - topTarget) < 0.08
            && !(_expanded && _measureCard);

        if (settled)
        {
            _curW = tw;
            _curH = th;
            _curR = targetR;
            _curTop = topTarget;
            _curScale = _scale;
        }
        return !settled;
    }

    private void ApplyFrameState()
    {
        _curScale = _scale;
        double w = Math.Max(30, _curW);
        double h = Math.Max(4, _curH);
        if (Math.Abs(_host.Width - w) > 0.01) _host.Width = w;
        if (Math.Abs(_host.Height - h) > 0.01) _host.Height = h;

        double r = Math.Max(2, Math.Min(_curR, h / 2.0));
        if (Math.Abs(_bg.CornerRadius.TopLeft - r) > 0.01) _bg.CornerRadius = new CornerRadius(r);

        double left = (WinW - w * _scale) / 2.0;
        double curLeft = Canvas.GetLeft(_host);
        if (double.IsNaN(curLeft) || Math.Abs(curLeft - left) > 0.01) Canvas.SetLeft(_host, left);
        double curTop = Canvas.GetTop(_host);
        if (double.IsNaN(curTop) || Math.Abs(curTop - _curTop) > 0.01) Canvas.SetTop(_host, _curTop);

        // В свёрнутом компактном состоянии окно не рисует тёмную подложку/рамку/тень:
        // непрозрачен только сам акцентный язычок, остальные пиксели (alpha=0) пропускают клики.
        ApplySurfaceStyle(!_expanded && _pillKind == PillKind.Compact && _exp <= 0.02);

        // content cross-fade
        double pillOp = Math.Clamp(1 - _exp * 2.1, 0, 1);
        if (Math.Abs(_pillLayer.Opacity - pillOp) > 0.001) _pillLayer.Opacity = pillOp;
        var pillVis = _exp < 0.52 ? Visibility.Visible : Visibility.Collapsed;
        if (_pillLayer.Visibility != pillVis) _pillLayer.Visibility = pillVis;

        double cardOp = Math.Clamp((_exp - 0.28) / 0.72, 0, 1);
        if (Math.Abs(_cardLayer.Opacity - cardOp) > 0.001) _cardLayer.Opacity = cardOp;
        var cardVis = _exp > 0.015 ? Visibility.Visible : Visibility.Collapsed;
        if (_cardLayer.Visibility != cardVis) _cardLayer.Visibility = cardVis;

        // hidden mode
        bool showHost = _enabled && _visibleNow();
        _host.Visibility = showHost ? Visibility.Visible : Visibility.Collapsed;
        _revealStrip.Visibility = _enabled && _mode == IslandMode.Hidden && !_revealed ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnFramesSettled()
    {
        if (_closed) return;
        try
        {
            _exp = _expanded ? 1.0 : 0.0;
            UpdateEqActive();
            RefreshCursorPresence(true);
            ScheduleDyn();
            UpdatePillDynamic();
            UpdateCardDynamic();
            // Редкая страховка от того, что WPF периодически возвращает окно в свои координаты (DPI)
            if ((DateTime.UtcNow - _lastEnforceAt).TotalSeconds >= 5)
            {
                _lastEnforceAt = DateTime.UtcNow;
                EnforceBounds();
            }
        }
        catch (Exception ex) { Log.Error("Остров: завершение анимации", ex); }
    }

    private void UpdateEqActive()
    {
        if (_pill.Eq == null) return;
        bool active = _pillKind == PillKind.Media && _c.Media.Current.IsPlaying
            && _pillLayer.Visibility == Visibility.Visible && _enabled && _visibleNow();
        _pill.Eq.Active = active;
    }

    private bool _visibleNow()
    {
        if (_mode == IslandMode.Hidden) return _revealed;
        return true;
    }

    private void MeasureCardNow()
    {
        _measureCard = false;
        try
        {
            double s = Math.Max(0.8, _scale);
            double maxHost = (WinH - TopMargin * 2) / s;
            double maxBody = Math.Max(180, maxHost - 14 - 20 - 40 - 10 - 6);
            _bodyScroll.MaxHeight = maxBody;
            // Прямой вызов Measure() на «чистом» предке не переизмеряет изменившееся содержимое
            // (инвалидация не поднимается сама по цепочке шаблонов ScrollViewer), поэтому явно
            // помечаем всю визуальную цепочку от контента до _cardHost.
            InvalidateMeasureUp(_body, _cardHost);
            _cardHost.InvalidateMeasure();
            _cardHost.Measure(new Size(CardWidth, double.PositiveInfinity));
            double h = _cardHost.DesiredSize.Height;
            if (double.IsInfinity(h) || double.IsNaN(h) || h < 80) h = 200;
            _cardMeasuredH = Math.Min(maxHost, Math.Max(90, h));
            _cardHost.InvalidateArrange();
            _cardHost.Arrange(new Rect(0, 0, CardWidth, _cardMeasuredH));
        }
        catch (Exception ex)
        {
            Log.Error("Измерение карточки", ex);
            _cardMeasuredH = 420;
        }
        if (_expanded) RequestFrames();
    }

    private static void InvalidateMeasureUp(UIElement from, UIElement stopAtInclusive)
    {
        DependencyObject? d = from;
        while (d != null)
        {
            if (d is UIElement ue) ue.InvalidateMeasure();
            if (ReferenceEquals(d, stopAtInclusive)) break;
            d = VisualTreeHelper.GetParent(d);
        }
    }

    // ---------------- adaptive dynamic timer ----------------

    private void SetDynInterval(int ms)
    {
        if (_dynTimer == null) return;
        var want = TimeSpan.FromMilliseconds(ms);
        if (_dynTimer.IsEnabled && _dynTimer.Interval == want) return;
        _dynTimer.Stop();
        _dynTimer.Interval = want;
        _dynTimer.Start();
    }

    private void ScheduleDyn()
    {
        if (_closed || !IsLoaded || !_enabled) { StopTimer(_dynTimer); return; }
        if (_mode == IslandMode.Hidden && !_revealed && !_expanded) { StopTimer(_dynTimer); return; }

        int ms = 1000;
        var tm = _c.Timers;
        var media = _c.Media.Current;
        bool timerTab = _expanded && _alertViewItem == null && _tab == (int)TabId.Timer;
        bool homeTab = _expanded && _alertViewItem == null && _tab == (int)TabId.Home;
        bool swVisible = _visibleNow() && (_pillKind == PillKind.Stopwatch || (timerTab && tm.StopwatchRunning));
        bool timerVisible = _visibleNow() && (_pillKind == PillKind.Timer || (timerTab && tm.TimerRunning));
        bool mediaVisible = _visibleNow() && ((_pillKind == PillKind.Media) || (homeTab && media.HasMedia));

        if (swVisible && tm.StopwatchRunning) ms = 100;
        else if ((timerVisible && tm.TimerRunning) || (mediaVisible && media.IsPlaying)) ms = 250;
        SetDynInterval(ms);
    }

    private void OnDynTick()
    {
        if (_closed) return;
        if (!_enabled || (_mode == IslandMode.Hidden && !_revealed && !_expanded))
        {
            StopTimer(_dynTimer);
            return;
        }
        UpdatePillDynamic();
        UpdateCardDynamic();
        UpdateNotesDueDynamic();
        UpdateEqActive();
    }

    // ---------------- hover / leave / auto-close ----------------

    private bool ComputeCursorInsideHost()
    {
        if (!IsLoaded || _host.Visibility != Visibility.Visible) return false;
        try
        {
            if (!NativeMethods.GetCursorPos(out var pt)) return false;
            double s = Monitor.Scale;
            double hostW = _host.Width * _scale * s;
            double hostH = _host.Height * _scale * s;
            double hostL = Monitor.CenterX - hostW / 2.0;
            double hostT = Monitor.BoundsPx.Top + _curTop * s;
            return pt.X >= hostL - 1 && pt.X <= hostL + hostW + 1 && pt.Y >= hostT - 1 && pt.Y <= hostT + hostH + 1;
        }
        catch { return false; }
    }

    /// <summary>Проверяет, где сейчас курсор, и при необходимости планирует сворачивание/скрытие (один вызов GetCursorPos).</summary>
    private void RefreshCursorPresence(bool schedule)
    {
        _cursorInside = ComputeCursorInsideHost();
        if (!schedule || !_enabled || _closed) return;

        if (_cursorInside)
        {
            StopTimer(_leaveTimer);
            StopTimer(_hiddenHideTimer);
            if (_openedExternally) _openedExternally = false;
            if (_expanded && _alertViewItem != null && _alertAutoShown)
            {
                _alertShownAt = DateTime.UtcNow;
                StopTimer(_alertCloseTimer);
            }
            return;
        }

        if (_mode == IslandMode.Hidden && _revealed && !_expanded && _c.CurrentAlert == null)
            ScheduleHiddenHide(450);

        if (!_expanded) return;
        if (_alertViewItem != null && _alertAutoShown && _alertSticky && !_pinned)
        {
            _alertShownAt = DateTime.UtcNow;
            ScheduleAlertClose(_alertAutoClose);
        }
        else if (!_typing && !_pinned && !_openedExternally && Mouse.Captured == null)
        {
            ScheduleLeaveCollapse(360);
        }
    }

    private void ScheduleLeaveCollapse(int ms)
    {
        StopTimer(_leaveTimer);
        _leaveTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(50, ms));
        _leaveTimer.Start();
    }

    private void ScheduleAlertClose(double seconds)
    {
        StopTimer(_alertCloseTimer);
        _alertCloseTimer.Interval = TimeSpan.FromSeconds(Math.Max(0.1, seconds));
        _alertCloseTimer.Start();
    }

    private void ScheduleHiddenHide(int ms)
    {
        StopTimer(_hiddenHideTimer);
        _hiddenHideTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(50, ms));
        _hiddenHideTimer.Start();
    }

    private void OnHostMouseEnter()
    {
        if (_closed) return;
        _cursorInside = true;
        StopTimer(_leaveTimer);
        StopTimer(_hiddenHideTimer);
        StopTimer(_hoverTimer);
        if (!_enabled) return;
        if (_openedExternally) _openedExternally = false;

        if (_mode == IslandMode.Hidden && !_revealed)
        {
            _revealed = true;
            RequestFrames();
        }
        if (_expanded)
        {
            if (_alertViewItem != null && _alertAutoShown)
            {
                _alertShownAt = DateTime.UtcNow;
                StopTimer(_alertCloseTimer);
            }
            return;
        }
        if (_mode == IslandMode.Game) return;
        if (_compactRequested || _pillKind == PillKind.Compact) return;
        if (!_c.Settings.HoverToExpand) return;
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(160);
        _hoverTimer.Start();
    }

    private void OnHoverTimerTick()
    {
        _hoverTimer.Stop();
        if (_closed || !_enabled || _expanded) return;
        if (_mode != IslandMode.Normal) return;
        if (_compactRequested || _pillKind == PillKind.Compact) return;
        if (!_c.Settings.HoverToExpand) return;
        if (!_host.IsMouseOver || Mouse.Captured != null) return;
        ExpandDefault();
    }

    private void OnHostMouseLeave()
    {
        if (_closed) return;
        StopTimer(_hoverTimer);
        if (_host.IsMouseOver) return;
        _cursorInside = false;
        if (!_enabled) return;

        if (_expanded)
        {
            if (_typing || _pinned) return;
            if (_alertViewItem != null && _alertAutoShown && _alertSticky)
            {
                _alertShownAt = DateTime.UtcNow;
                ScheduleAlertClose(_alertAutoClose);
                return;
            }
            if (!_openedExternally) ScheduleLeaveCollapse(360);
        }
        else if (_mode == IslandMode.Hidden && _revealed && _c.CurrentAlert == null)
        {
            ScheduleHiddenHide(450);
        }
    }

    private void OnLeaveTimerTick()
    {
        _leaveTimer.Stop();
        if (_closed || !_enabled || !_expanded || _typing || _pinned || _openedExternally || Mouse.Captured != null) return;
        RefreshCursorPresence(false);
        if (!_cursorInside) Collapse(dismissAlert: true);
    }

    private void OnAlertCloseTimerTick()
    {
        _alertCloseTimer.Stop();
        if (_closed || !_expanded || _alertViewItem == null || !_alertAutoShown || _pinned) return;
        RefreshCursorPresence(false);
        if (_cursorInside) return;
        if (_alertSticky)
        {
            double elapsed = (DateTime.UtcNow - _alertShownAt).TotalSeconds;
            if (elapsed >= _alertAutoClose) Collapse(dismissAlert: true);
            else ScheduleAlertClose(_alertAutoClose - elapsed);
        }
    }

    private void OnHiddenHideTimerTick()
    {
        _hiddenHideTimer.Stop();
        if (_closed || _mode != IslandMode.Hidden || !_revealed || _expanded || _c.CurrentAlert != null) return;
        RefreshCursorPresence(false);
        if (!_cursorInside)
        {
            _revealed = false;
            RequestFrames();
        }
    }

    private void RevealFromStrip()
    {
        if (_closed || !_enabled || _mode != IslandMode.Hidden || _revealed) return;
        _revealed = true;
        RequestFrames();
        ScheduleHiddenHide(700);
    }

    // ---------------- events from window chrome (header) ----------------

    private void TogglePin()
    {
        _pinned = !_pinned;
        UpdateHeader();
        if (!_pinned)
        {
            StopTimer(_leaveTimer);
            RefreshCursorPresence(true);
        }
    }
}
