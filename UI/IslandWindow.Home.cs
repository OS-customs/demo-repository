using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using TopIsland.Services;

namespace TopIsland.UI;

public sealed partial class IslandWindow
{
    private Path? _homePlayIcon;
    private Path? _homeShuffleIcon;
    private Path? _homeRepeatIcon;
    private Path? _homeVolIcon;
    private MiniSlider? _homeVolume;
    private string _homeArtKey = "";
    private long _homeClockKey = -1;
    private int _homeDayKey = -1;
    private bool _homeHasBattery;
    private bool _statsHasBattery;
    private (bool online, bool known, bool pending, bool failed, int mode, int pendingMode, bool boost, string prof, double pl1, double pl2, bool oc, string err) _homePerfKey;
    private bool _homePerfKeyValid;
    private readonly Dictionary<int, Border> _homeModeChips = new();
    private readonly Dictionary<int, TextBlock> _homeModeLabels = new();

    private static readonly Color RingViolet = Color.FromRgb(0xA7, 0x8B, 0xFA);
    private static readonly Color RingCyan = Color.FromRgb(0x38, 0xBD, 0xF8);
    private static readonly Color RingGreen = Color.FromRgb(0x34, 0xD3, 0x7A);

    private static string FullDate(DateTime now)
    {
        try
        {
            string s = now.ToString("dddd, d MMMM", Ru);
            if (s.Length > 0) s = char.ToUpperInvariant(s[0]) + s.Substring(1);
            return s;
        }
        catch { return now.ToString("dd.MM.yyyy"); }
    }

    private Border BuildRingCell(string label, Color color, out Ring ring, out TextBlock value)
    {
        var t = T;
        ring = new Ring { Size = 50, Thickness = 5 };
        ring.SetBrushes(Ui.B(color), t.TrackBrush);
        value = Ui.Text("—", 11.5, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        value.HorizontalAlignment = HorizontalAlignment.Center;
        value.VerticalAlignment = VerticalAlignment.Center;
        var overlay = new Grid { Width = 50, Height = 50, HorizontalAlignment = HorizontalAlignment.Center };
        overlay.Children.Add(ring);
        overlay.Children.Add(value);
        var sp = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(overlay);
        var lab = Ui.Text(label, 10, t.SubBrush, FontWeights.SemiBold);
        lab.HorizontalAlignment = HorizontalAlignment.Center;
        lab.Margin = new Thickness(0, 7, 0, 0);
        sp.Children.Add(lab);
        var b = Panel(sp, 16, new Thickness(4, 12, 4, 10));
        b.Margin = new Thickness(4, 0, 4, 0);
        return b;
    }

    private FrameworkElement BuildHomeTab()
    {
        var t = T;
        var root = new StackPanel { Orientation = Orientation.Vertical };
        var now = DateTime.Now;
        var st = _c.Stats.Current;
        var w = _c.Weather.Current;
        var m = _c.Media.Current;

        // ---------- hero: clock + weather ----------
        var hero = new Grid();
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var clk = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        _dyn.HomeClock = Ui.Text(now.ToString("HH:mm"), 46, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        _dyn.HomeClock.Margin = new Thickness(-2, 0, 0, 0);
        _dyn.HomeDate = Ui.Text(FullDate(now), 13.5, t.SubBrush, FontWeights.Medium);
        _dyn.HomeDate.Margin = new Thickness(0, 2, 0, 0);
        clk.Children.Add(_dyn.HomeClock);
        clk.Children.Add(_dyn.HomeDate);
        Grid.SetColumn(clk, 0);
        hero.Children.Add(clk);

        var wpanel = Panel(null, 18, new Thickness(12, 10, 14, 10));
        wpanel.VerticalAlignment = VerticalAlignment.Center;
        var wrow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _dyn.HomeWeatherGlyph = new WeatherGlyph { Width = 42, Height = 42, Size = 42, Category = w.HasData ? w.Category : "cloud" };
        _dyn.HomeWeatherGlyph.Margin = new Thickness(0, 0, 8, 0);
        wrow.Children.Add(_dyn.HomeWeatherGlyph);
        var wtext = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        _dyn.HomeWeatherTemp = Ui.Text(w.TempText, 21, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        _dyn.HomeWeatherDesc = Ui.Text(w.HasData ? w.Description : "погода…", 11, t.SubBrush, FontWeights.Medium);
        _dyn.HomeWeatherDesc.MaxWidth = 132;
        wtext.Children.Add(_dyn.HomeWeatherTemp);
        wtext.Children.Add(_dyn.HomeWeatherDesc);
        wrow.Children.Add(wtext);
        wpanel.Child = wrow;
        Grid.SetColumn(wpanel, 1);
        hero.Children.Add(wpanel);
        root.Children.Add(hero);

        // ---------- rings ----------
        // На настольном ПК (нет батареи) показываем только CPU/GPU/RAM — без пустого кружка «Батарея».
        var hasBattery = _c.Stats.Current.HasBattery;
        _homeHasBattery = hasBattery;
        root.Children.Add(Spacer(14));
        var rings = new Grid { Margin = new Thickness(-4, 0, -4, 0) };
        int ringCount = hasBattery ? 4 : 3;
        for (int i = 0; i < ringCount; i++) rings.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var cCpu = BuildRingCell("CPU", t.Accent, out var rCpu, out var vCpu);
        var cGpu = BuildRingCell("GPU", RingViolet, out var rGpu, out var vGpu);
        var cRam = BuildRingCell("RAM", RingCyan, out var rRam, out var vRam);
        Grid.SetColumn(cCpu, 0); Grid.SetColumn(cGpu, 1); Grid.SetColumn(cRam, 2);
        rings.Children.Add(cCpu); rings.Children.Add(cGpu); rings.Children.Add(cRam);
        _dyn.RingCpu = rCpu; _dyn.RingGpu = rGpu; _dyn.RingRam = rRam;
        _dyn.RingCpuVal = vCpu; _dyn.RingGpuVal = vGpu; _dyn.RingRamVal = vRam;
        if (hasBattery)
        {
            var cBat = BuildRingCell("Батарея", RingGreen, out var rBat, out var vBat);
            Grid.SetColumn(cBat, 3);
            rings.Children.Add(cBat);
            _dyn.RingBat = rBat;
            _dyn.RingBatVal = vBat;
        }
        root.Children.Add(rings);

        // ---------- режимы производительности MECHREVO (прямое управление без центра управления) ----------
        root.Children.Add(Spacer(14));
        root.Children.Add(BuildHomePerformance());

        // ---------- now playing ----------
        root.Children.Add(Spacer(14));
        root.Children.Add(BuildHomePlayer(m));
        return root;
    }

    private FrameworkElement BuildHomePerformance()
    {
        var t = T;
        _homeModeChips.Clear();
        _homeModeLabels.Clear();

        var stack = new StackPanel { Orientation = Orientation.Vertical };

        var head = new Grid { Margin = new Thickness(2, 0, 2, 0) };
        _dyn.HomePerfStatus = Ui.Text("Режимы MECHREVO", 12.5, t.TextBrush, FontWeights.SemiBold);
        _dyn.HomePerfStatus.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(_dyn.HomePerfStatus);
        _dyn.HomePerfConn = Ui.Text("…", 10.5, t.SubBrush, FontWeights.SemiBold);
        _dyn.HomePerfConn.HorizontalAlignment = HorizontalAlignment.Right;
        _dyn.HomePerfConn.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(_dyn.HomePerfConn);
        stack.Children.Add(head);

        var grid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        for (int i = 0; i < CcuModeList.Length; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < CcuModeList.Length; i++)
        {
            int mode = CcuModeList[i].Mode;
            var lab = Ui.Text(CcuModeList[i].Label, 10, t.TextBrush, FontWeights.SemiBold);
            lab.TextAlignment = TextAlignment.Center;
            lab.TextTrimming = TextTrimming.None;
            var chip = new Border
            {
                CornerRadius = new CornerRadius(11), Padding = new Thickness(2, 9, 2, 9), Child = lab,
                Cursor = Cursors.Hand, BorderThickness = new Thickness(1), BorderBrush = t.BorderBrush,
                Background = t.InnerBrush, RenderTransformOrigin = new Point(0.5, 0.5), SnapsToDevicePixels = true,
                Margin = new Thickness(i == 0 ? 0 : 3, 0, i == CcuModeList.Length - 1 ? 0 : 3, 0),
            };
            chip.MouseEnter += (_, _) => { chip.Tag = "hover"; StyleHomeModeChip(mode); };
            chip.MouseLeave += (_, _) => { chip.RenderTransform = Transform.Identity; chip.Tag = null; StyleHomeModeChip(mode); };
            chip.MouseLeftButtonDown += (_, e) => { chip.RenderTransform = new ScaleTransform(0.96, 0.96); e.Handled = true; };
            chip.MouseLeftButtonUp += (_, e) =>
            {
                chip.RenderTransform = Transform.Identity;
                if (!chip.IsMouseOver) return;
                SelectCcuMode(mode);
                e.Handled = true;
            };
            _homeModeChips[mode] = chip;
            _homeModeLabels[mode] = lab;
            Grid.SetColumn(chip, i);
            grid.Children.Add(chip);
        }
        stack.Children.Add(grid);

        _dyn.HomePerfSub = Ui.Text("…", 10.5, t.SubBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 15);
        _dyn.HomePerfSub.Margin = new Thickness(2, 8, 2, 0);
        stack.Children.Add(_dyn.HomePerfSub);

        var panel = Panel(stack, 16, new Thickness(12, 10, 12, 10));
        _homePerfKeyValid = false;
        UpdateHomePerformanceDynamic();
        return panel;
    }

    private void StyleHomeModeChip(int mode)
    {
        if (!_homeModeChips.TryGetValue(mode, out var chip) || !_homeModeLabels.TryGetValue(mode, out var label)) return;
        var t = T;
        var s = _c.Ccu.Snapshot;
        bool online = s.Connected;
        bool active = online && s.HasFanStatus && s.OperatingMode == mode;
        bool pending = online && s.PendingMode == mode;
        bool hover = online && chip.Tag as string == "hover";
        if (active)
        {
            SetBg(chip, t.AccentBrush);
            SetBorder(chip, t.AccentBrush);
            SetFg(label, t.OnAccentBrush);
        }
        else if (pending)
        {
            SetBg(chip, A(t.Accent, 0.16));
            SetBorder(chip, t.AccentBrush);
            SetFg(label, t.AccentBrush);
        }
        else
        {
            SetBg(chip, hover ? t.TrackBrush : t.InnerBrush);
            SetBorder(chip, t.BorderBrush);
            SetFg(label, online ? t.TextBrush : t.SubBrush);
        }
        SetOpacity(chip, online ? 1.0 : 0.55);
        var cur = online ? Cursors.Hand : Cursors.Arrow;
        if (!ReferenceEquals(chip.Cursor, cur)) chip.Cursor = cur;
    }

    private void UpdateHomePerformanceDynamic()
    {
        if (_homeModeChips.Count == 0) return;
        try
        {
            var t = T;
            var s = _c.Ccu.Snapshot;
            var now = DateTime.UtcNow;
            bool online = s.Connected;
            bool known = online && s.HasFanStatus;
            bool pending = online && s.PendingMode >= 0;
            bool failed = s.ModeError.Length > 0 && s.ModeErrorAtUtc != default && (now - s.ModeErrorAtUtc).TotalSeconds < 12;

            // Обновляем тексты и чипы только когда реально изменилось состояние телеметрии (а не каждый тик).
            var key = (online, known, pending, failed, s.OperatingMode, s.PendingMode, s.FanBoost,
                s.ProfileName ?? "", s.CpuPl1, s.CpuPl2, s.OverClocking, s.ModeError ?? "");
            if (_homePerfKeyValid && key.Equals(_homePerfKey)) return;
            _homePerfKey = key;
            _homePerfKeyValid = true;

            if (_dyn.HomePerfStatus != null)
            {
                if (!online) SetText(_dyn.HomePerfStatus, "Режимы MECHREVO");
                else if (!s.HasFanStatus) SetText(_dyn.HomePerfStatus, "Режимы MECHREVO · подключение…");
                else SetText(_dyn.HomePerfStatus, "Режим «" + CcuModeName(s.OperatingMode) + "»" + (s.FanBoost ? " · ускорение" : ""));
            }
            if (_dyn.HomePerfConn != null)
            {
                SetText(_dyn.HomePerfConn, pending ? "применение…" : !online ? "нет связи" : !s.HasFanStatus ? "…" : "MECHREVO");
                SetFg(_dyn.HomePerfConn, pending || known ? t.AccentBrush : t.SubBrush);
            }
            foreach (var kv in _homeModeChips) StyleHomeModeChip(kv.Key);

            if (_dyn.HomePerfSub != null)
            {
                if (pending)
                {
                    SetText(_dyn.HomePerfSub, "Применяется режим «" + CcuModeName(s.PendingMode) + "»…");
                    SetFg(_dyn.HomePerfSub, t.AccentBrush);
                }
                else if (failed)
                {
                    SetText(_dyn.HomePerfSub, s.ModeError + ". Нажмите нужный режим ещё раз.");
                    SetFg(_dyn.HomePerfSub, t.AccentBrush);
                }
                else if (!online)
                {
                    SetText(_dyn.HomePerfSub, "Штатный центр MECHREVO не запущен — переключение режимов недоступно");
                    SetFg(_dyn.HomePerfSub, t.SubBrush);
                }
                else if (!s.HasFanStatus)
                {
                    SetText(_dyn.HomePerfSub, "Запрос текущего режима…");
                    SetFg(_dyn.HomePerfSub, t.SubBrush);
                }
                else
                {
                    string prof = string.IsNullOrWhiteSpace(s.ProfileName) ? "—" : s.ProfileName;
                    string sub = "Профиль " + prof + " · PL1 " + s.CpuPl1.ToString("0", Ru) + " Вт · PL2 " + s.CpuPl2.ToString("0", Ru) + " Вт";
                    if (s.OverClocking) sub += " · OC";
                    SetText(_dyn.HomePerfSub, sub);
                    SetFg(_dyn.HomePerfSub, t.SubBrush);
                }
            }
        }
        catch (Exception ex) { Log.Error("Главная: режимы MECHREVO", ex); }
    }

    private FrameworkElement BuildHomePlayer(MediaSnapshot m)
    {
        var t = T;
        _homePlayIcon = null; _homeShuffleIcon = null; _homeRepeatIcon = null; _homeVolIcon = null; _homeVolume = null;
        _homeArtKey = m.TrackKey + "|" + m.ArtKey;

        var stack = new StackPanel { Orientation = Orientation.Vertical };

        if (!m.HasMedia)
        {
            var empty = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 8) };
            var ic = Icons.Make(Icons.Music, 28, t.SubBrush, 0.7);
            ic.Margin = new Thickness(0, 0, 0, 8);
            empty.Children.Add(ic);
            var e1 = Ui.Text("Сейчас ничего не играет", 13.5, t.TextBrush, FontWeights.SemiBold);
            e1.HorizontalAlignment = HorizontalAlignment.Center;
            var e2 = Ui.Text("Включите музыку или видео в браузере или плеере", 11.5, t.SubBrush, FontWeights.Medium);
            e2.HorizontalAlignment = HorizontalAlignment.Center;
            e2.Margin = new Thickness(0, 3, 0, 0);
            empty.Children.Add(e1); empty.Children.Add(e2);
            stack.Children.Add(empty);
            return Panel(stack, 20, new Thickness(16, 14, 16, 14));
        }

        // header line
        var top = new Grid();
        var lab = Ui.Text("СЕЙЧАС ИГРАЕТ", 10, t.SubBrush, FontWeights.SemiBold, opacity: 0.9);
        lab.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(lab);
        var appChip = Chip(string.IsNullOrWhiteSpace(m.AppName) ? "Медиа" : m.AppName, A(t.Accent, 0.14), t.AccentBrush, 10, 8, 3);
        appChip.HorizontalAlignment = HorizontalAlignment.Right;
        top.Children.Add(appChip);
        stack.Children.Add(top);

        // art + titles + volume
        var row = new Grid { Margin = new Thickness(0, 11, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var art = Ui.RoundImage(m.Art, 62, 16, t.Brush(ThemeRuntime.WithAlpha(t.Accent, 0.16)), Icons.Make(Icons.Music, 26, t.AccentBrush));
        art.VerticalAlignment = VerticalAlignment.Center;
        art.Margin = new Thickness(0, 0, 13, 0);
        Grid.SetColumn(art, 0);
        row.Children.Add(art);

        var titles = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        _dyn.HomePlayerTitle = Ui.Text(string.IsNullOrWhiteSpace(m.Title) ? "Без названия" : m.Title, 16, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        string sub = string.IsNullOrWhiteSpace(m.Artist) ? "" : m.Artist;
        if (!string.IsNullOrWhiteSpace(m.Album)) sub = sub.Length > 0 ? sub + " · " + m.Album : m.Album;
        if (sub.Length == 0) sub = m.AppName;
        _dyn.HomePlayerSub = Ui.Text(sub, 12, t.SubBrush, FontWeights.Medium);
        _dyn.HomePlayerSub.Margin = new Thickness(0, 3, 0, 0);
        titles.Children.Add(_dyn.HomePlayerTitle);
        titles.Children.Add(_dyn.HomePlayerSub);
        Grid.SetColumn(titles, 1);
        row.Children.Add(titles);

        var volWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _homeVolIcon = Icons.Make(m.IsMuted ? Icons.VolumeOff : Icons.Volume, 18, m.IsMuted ? t.AccentBrush : t.SubBrush);
        var volBtn = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(9), Background = Brushes.Transparent, Child = _homeVolIcon, Cursor = System.Windows.Input.Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
        volBtn.MouseEnter += (_, _) => volBtn.Background = A(t.Text, 0.07);
        volBtn.MouseLeave += (_, _) => volBtn.Background = Brushes.Transparent;
        volBtn.MouseLeftButtonUp += (_, e) => { _c.Media.ToggleMute(); e.Handled = true; };
        volWrap.Children.Add(volBtn);

        _homeVolume = new MiniSlider
        {
            Width = 78, Minimum = 0, Maximum = 1, Value = Math.Clamp(_c.Audio.Volume, 0, 1),
            Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        _homeVolume.SetBrushes(t.TrackBrush, t.AccentBrush, t.TextBrush);
        _homeVolume.ValueChanged += v =>
        {
            try { _c.Audio.SetVolume((float)v); } catch { }
        };
        volWrap.Children.Add(_homeVolume);
        Grid.SetColumn(volWrap, 2);
        row.Children.Add(volWrap);
        stack.Children.Add(row);

        // progress
        _dyn.HomeProgress = new ProgressBarLite { Height = 5, BarHeight = 5, Margin = new Thickness(0, 13, 0, 0) };
        _dyn.HomeProgress.SetBrushes(t.TrackBrush, t.AccentBrush);
        stack.Children.Add(_dyn.HomeProgress);
        var times = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        _dyn.HomePos = Ui.Text("0:00", 10.5, t.SubBrush, FontWeights.Medium, Ui.DisplayFont);
        _dyn.HomePos.HorizontalAlignment = HorizontalAlignment.Left;
        _dyn.HomeDur = Ui.Text("0:00", 10.5, t.SubBrush, FontWeights.Medium, Ui.DisplayFont);
        _dyn.HomeDur.HorizontalAlignment = HorizontalAlignment.Right;
        times.Children.Add(_dyn.HomePos);
        times.Children.Add(_dyn.HomeDur);
        stack.Children.Add(times);

        // controls
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };

        Border IconBtn(string iconData, Action act, out Path icon, double size = 38, double iconSize = 20)
        {
            icon = Icons.Make(iconData, iconSize, t.SubBrush);
            var b = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Brushes.Transparent, Child = icon, Cursor = System.Windows.Input.Cursors.Hand, Margin = new Thickness(4, 0, 4, 0), RenderTransformOrigin = new Point(0.5, 0.5) };
            b.MouseEnter += (_, _) => b.Background = A(t.Text, 0.07);
            b.MouseLeave += (_, _) => { b.Background = Brushes.Transparent; b.RenderTransform = Transform.Identity; };
            b.MouseLeftButtonDown += (_, e) => { b.RenderTransform = new ScaleTransform(0.92, 0.92); e.Handled = true; };
            b.MouseLeftButtonUp += (_, e) => { b.RenderTransform = Transform.Identity; if (b.IsMouseOver) act(); e.Handled = true; };
            return b;
        }

        controls.Children.Add(IconBtn(Icons.Shuffle, () => { _c.Media.ToggleShuffle(); UpdateCardDynamic(); }, out _homeShuffleIcon));
        controls.Children.Add(IconBtn(Icons.Prev, () => _c.Media.Prev(), out _));
        _homePlayIcon = Icons.Make(m.IsPlaying ? Icons.Pause : Icons.Play, 22, t.OnAccentBrush);
        var play = new Border
        {
            Width = 46, Height = 46, CornerRadius = new CornerRadius(23), Background = t.AccentBrush, Child = _homePlayIcon,
            Cursor = System.Windows.Input.Cursors.Hand, Margin = new Thickness(8, 0, 8, 0), RenderTransformOrigin = new Point(0.5, 0.5),
        };
        play.MouseEnter += (_, _) => play.Background = t.Brush(ThemeRuntime.Mix(t.Accent, Colors.White, 0.12));
        play.MouseLeave += (_, _) => { play.Background = t.AccentBrush; play.RenderTransform = Transform.Identity; };
        play.MouseLeftButtonDown += (_, e) => { play.RenderTransform = new ScaleTransform(0.93, 0.93); e.Handled = true; };
        play.MouseLeftButtonUp += (_, e) => { play.RenderTransform = Transform.Identity; if (play.IsMouseOver) { _c.Media.TogglePlayPause(); e.Handled = true; } };
        controls.Children.Add(play);
        controls.Children.Add(IconBtn(Icons.Next, () => _c.Media.Next(), out _));
        var repBtn = IconBtn(Icons.Repeat, () => { _c.Media.CycleRepeat(); UpdateCardDynamic(); }, out _homeRepeatIcon);
        controls.Children.Add(repBtn);
        stack.Children.Add(controls);

        return Panel(stack, 20, new Thickness(16, 13, 16, 13));
    }

    private void UpdateHomeWeather()
    {
        try
        {
            var w = _c.Weather.Current;
            SetText(_dyn.HomeWeatherTemp, w.TempText);
            SetText(_dyn.HomeWeatherDesc, w.HasData ? w.Description : "погода…");
            _dyn.HomeWeatherGlyph?.SetCategory(w.HasData ? w.Category : "cloud");
        }
        catch { }
    }

    private void RefreshHomeMediaIfNeeded()
    {
        if (_expanded && _alertViewItem == null && _tab == 0 && _dyn.HomePlayerTitle != null)
        {
            var m = _c.Media.Current;
            if (!m.HasMedia) { RefreshCardBody(force: true); }
        }
    }

    private void UpdateHomeDynamic(DateTime now)
    {
        var st = _c.Stats.Current;
        var m = _c.Media.Current;
        var t = T;
        // Ноутбук/ПК с батареей определяется на лету: если признак появился или пропал — перестраиваем вкладку.
        if (_homeHasBattery != st.HasBattery)
        {
            RefreshCardBody(force: true);
            return;
        }
        long clockKey = now.Year * 100000000L + now.Month * 1000000L + now.Day * 10000L + now.Hour * 100L + now.Minute;
        if (_homeClockKey != clockKey)
        {
            _homeClockKey = clockKey;
            SetText(_dyn.HomeClock, now.ToString("HH:mm"));
        }
        int dayKey = now.Year * 1000 + now.DayOfYear;
        if (_homeDayKey != dayKey)
        {
            _homeDayKey = dayKey;
            SetText(_dyn.HomeDate, FullDate(now));
        }

        if (_dyn.RingCpu != null && _dyn.RingCpuVal != null) { _dyn.RingCpu.Value = st.Cpu / 100.0; SetText(_dyn.RingCpuVal, $"{st.Cpu:0}%"); }
        if (_dyn.RingGpu != null && _dyn.RingGpuVal != null)
        {
            _dyn.RingGpu.Value = st.HasGpu ? st.GpuUtil / 100.0 : 0;
            SetText(_dyn.RingGpuVal, st.HasGpu ? $"{st.GpuUtil:0}%" : "—");
        }
        if (_dyn.RingRam != null && _dyn.RingRamVal != null) { _dyn.RingRam.Value = st.RamPercent / 100.0; SetText(_dyn.RingRamVal, $"{st.RamPercent:0}%"); }
        if (_dyn.RingBat != null && _dyn.RingBatVal != null)
        {
            _dyn.RingBat.Value = st.HasBattery ? st.BatteryPercent / 100.0 : 0;
            SetText(_dyn.RingBatVal, st.HasBattery ? $"{st.BatteryPercent}%" : "—");
        }
        UpdateHomeWeather();
        UpdateHomePerformanceDynamic();

        if (_dyn.HomePlayerTitle != null)
        {
            if (!m.HasMedia) return;
            SetText(_dyn.HomePlayerTitle, string.IsNullOrWhiteSpace(m.Title) ? "Без названия" : m.Title);
            string sub = string.IsNullOrWhiteSpace(m.Artist) ? "" : m.Artist;
            if (!string.IsNullOrWhiteSpace(m.Album)) sub = sub.Length > 0 ? sub + " · " + m.Album : m.Album;
            if (sub.Length == 0) sub = m.AppName;
            SetText(_dyn.HomePlayerSub, sub);
            // Геометрии иконок кэшируются и присваиваются только при смене состояния (без Geometry.Parse на каждом тике).
            SetGeo(_homePlayIcon, m.IsPlaying ? Icons.Pause : Icons.Play);
            SetFill(_homeShuffleIcon, m.Shuffle ? t.AccentBrush : t.SubBrush);
            SetFill(_homeRepeatIcon, m.RepeatMode != 0 ? t.AccentBrush : t.SubBrush);
            SetGeo(_homeVolIcon, m.IsMuted ? Icons.VolumeOff : Icons.Volume);
            SetFill(_homeVolIcon, m.IsMuted ? t.AccentBrush : t.SubBrush);
            double pos = m.Position.TotalSeconds + (m.IsPlaying ? (now - m.SampledAt).TotalSeconds : 0);
            if (pos < 0) pos = 0;
            double dur = m.Duration.TotalSeconds;
            if (dur > 0 && pos > dur) pos = dur;
            _dyn.HomeProgress?.SetValue(dur > 0 ? pos / dur : 0);
            SetText(_dyn.HomePos, FormatClock(pos));
            SetText(_dyn.HomeDur, FormatClock(dur));
        }
    }

    private static string FormatClock(double seconds)
    {
        if (seconds < 0 || double.IsNaN(seconds)) seconds = 0;
        int s = (int)seconds;
        if (s >= 3600) return $"{(s / 3600)}:{(s / 60) % 60:00}:{s % 60:00}";
        return $"{s / 60}:{s % 60:00}";
    }

    // ================= STATS TAB =================

    private Border BuildStatPanel(string label, Color color, out TextBlock value, out ProgressBarLite bar, out TextBlock sub)
    {
        var t = T;
        var g = new Grid();
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new Grid();
        var lab = Ui.Text(label, 12.5, t.TextBrush, FontWeights.SemiBold);
        lab.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(lab);
        value = Ui.Text("—", 14, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        value.HorizontalAlignment = HorizontalAlignment.Right;
        value.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(value);
        Grid.SetRow(head, 0);
        g.Children.Add(head);

        bar = new ProgressBarLite { Height = 5, BarHeight = 5, Margin = new Thickness(0, 8, 0, 0) };
        bar.SetBrushes(t.TrackBrush, Ui.B(color));
        Grid.SetRow(bar, 1);
        g.Children.Add(bar);

        sub = Ui.Text("", 11.5, t.SubBrush, FontWeights.Medium);
        sub.Margin = new Thickness(0, 7, 0, 0);
        Grid.SetRow(sub, 2);
        g.Children.Add(sub);

        return Panel(g, 16, new Thickness(14, 11, 14, 11));
    }

    private FrameworkElement BuildStatsTab()
    {
        var root = new StackPanel { Orientation = Orientation.Vertical };
        var t = T;
        var hasBattery = _c.Stats.Current.HasBattery;
        _statsHasBattery = hasBattery;

        var head = new Grid { Margin = new Thickness(2, 0, 2, 10) };
        var h1 = Ui.Text("Система", 16, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        h1.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(h1);
        _dyn.StUptime = Ui.Text("", 11.5, t.SubBrush, FontWeights.Medium);
        _dyn.StUptime.HorizontalAlignment = HorizontalAlignment.Right;
        _dyn.StUptime.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(_dyn.StUptime);
        root.Children.Add(head);

        Border P(string label, Color color, out TextBlock val, out ProgressBarLite bar, out TextBlock sub)
        {
            var p = BuildStatPanel(label, color, out val, out bar, out sub);
            p.Margin = new Thickness(0, 0, 0, 8);
            return p;
        }

        root.Children.Add(P("Процессор", t.Accent, out _dyn.StCpu, out _dyn.StCpuBar, out _dyn.StCpuLine));
        root.Children.Add(P("Видеокарта", RingViolet, out _dyn.StGpu, out _dyn.StGpuBar, out _dyn.StGpuLine));
        root.Children.Add(P("Оперативная память", RingCyan, out _dyn.StRam, out _dyn.StRamBar, out _dyn.StRamLine));
        root.Children.Add(P("Диск C:", RingGreen, out _dyn.StDisk, out _dyn.StDiskBar, out _dyn.StDiskLine));
        if (hasBattery)
            root.Children.Add(P("Батарея", Color.FromRgb(0xFF, 0xC8, 0x3D), out _dyn.StBat, out _dyn.StBatBar, out _dyn.StBatLine));

        // сеть
        var net = new Grid();
        var netLeft = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        var nl = Ui.Text("Сеть", 12.5, t.TextBrush, FontWeights.SemiBold);
        var ns = Ui.Text("Задержка до 1.1.1.1 (ICMP)", 11.5, t.SubBrush, FontWeights.Medium);
        ns.Margin = new Thickness(0, 3, 0, 0);
        netLeft.Children.Add(nl); netLeft.Children.Add(ns);
        net.Children.Add(netLeft);
        _dyn.StPing = Ui.Text("— мс", 14, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        _dyn.StPing.HorizontalAlignment = HorizontalAlignment.Right;
        _dyn.StPing.VerticalAlignment = VerticalAlignment.Center;
        net.Children.Add(_dyn.StPing);
        root.Children.Add(Panel(net, 16, new Thickness(14, 11, 14, 12)));

        return root;
    }

    private void UpdateStatsDynamic()
    {
        var st = _c.Stats.Current;
        if (_dyn.StCpu == null) return;
        if (_statsHasBattery != st.HasBattery)
        {
            RefreshCardBody(force: true);
            return;
        }
        SetText(_dyn.StCpu, $"{st.Cpu:0}%");
        _dyn.StCpuBar?.SetValue(st.Cpu / 100.0);
        SetText(_dyn.StCpuLine, $"{Environment.ProcessorCount} логических ядер · обновление каждую секунду");

        if (st.HasGpu)
        {
            SetText(_dyn.StGpu, st.GpuTemp > 0.5 ? $"{st.GpuUtil:0}% · {st.GpuTemp:0}°C" : $"{st.GpuUtil:0}%");
            _dyn.StGpuBar?.SetValue(st.GpuUtil / 100.0);
            string mem = st.GpuMemTotalMb > 0 ? $" · память {st.GpuMemUsedMb / 1024.0:0.0} / {st.GpuMemTotalMb / 1024.0:0.0} ГБ" : "";
            SetText(_dyn.StGpuLine, (string.IsNullOrWhiteSpace(st.GpuName) ? "NVIDIA GPU" : st.GpuName) + mem);
        }
        else
        {
            SetText(_dyn.StGpu, "—");
            _dyn.StGpuBar?.SetValue(0);
            SetText(_dyn.StGpuLine, "Нет данных о GPU (счётчики Windows и центр MECHREVO недоступны)");
        }

        SetText(_dyn.StRam, $"{st.RamPercent:0}%");
        _dyn.StRamBar?.SetValue(st.RamPercent / 100.0);
        SetText(_dyn.StRamLine, $"{st.RamUsedGb:0.0} / {st.RamTotalGb:0.0} ГБ занято");

        SetText(_dyn.StDisk, $"{st.DiskPercent:0}%");
        _dyn.StDiskBar?.SetValue(st.DiskPercent / 100.0);
        SetText(_dyn.StDiskLine, $"{st.DiskUsedGb:0} / {st.DiskTotalGb:0} ГБ занято");

        if (st.HasBattery)
        {
            SetText(_dyn.StBat, $"{st.BatteryPercent}%");
            _dyn.StBatBar?.SetValue(st.BatteryPercent / 100.0);
            SetText(_dyn.StBatLine, st.OnAc ? "Питание от сети · идёт зарядка" : "Питание от батареи");
        }
        else
        {
            SetText(_dyn.StBat, "—");
            _dyn.StBatBar?.SetValue(0);
            SetText(_dyn.StBatLine, "Батарея не обнаружена (настольный ПК)");
        }

        SetText(_dyn.StPing, st.PingMs >= 0 ? $"{st.PingMs} мс" : "— мс");
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        SetText(_dyn.StUptime, up.TotalDays >= 1 ? $"аптайм {(int)up.TotalDays} д {up.Hours} ч {up.Minutes} мин" : $"аптайм {up.Hours} ч {up.Minutes} мин");
    }
}
