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
    private enum CtrlKind { Wifi, Bluetooth, Airplane }

    private sealed class CtrlTile
    {
        public CtrlKind Kind;
        public Border Box = null!;
        public Border IconBox = null!;
        public Path Icon = null!;
        public TextBlock Title = null!, Sub = null!;
        public bool Hover;
    }

    private readonly List<CtrlTile> _ctrlTiles = new();
    private readonly Dictionary<PowerMode, Border> _powerChips = new();
    private readonly Dictionary<PowerMode, TextBlock> _powerLabels = new();
    private DateTime _airArmedUntil = default;
    private DateTime _lockArmedUntil = default;
    private DateTime _ccBrightTouchedAt = DateTime.MinValue;
    private string _ccLockDefault = "Заблокировать ПК";

    // ================= CONTROL CENTER TAB =================

    private FrameworkElement BuildControlTab()
    {
        var t = T;
        var s = _c.Settings;
        var cc = _c.Control;
        var audio = _c.Audio;
        _ctrlTiles.Clear();
        _powerChips.Clear();
        _powerLabels.Clear();
        _ccuModeChips.Clear();
        _ccuModeLabels.Clear();
        _ccuModeBadges.Clear();
        _airArmedUntil = default;
        _lockArmedUntil = default;
        if (_ctrlWifiOpen) return BuildWifiView();
        if (_ctrlBtOpen) return BuildBtView();
        if (_ctrlAudioOpen) return BuildAudioView();
        if (_ctrlVendorOpen) return BuildVendorView();

        var root = new StackPanel { Orientation = Orientation.Vertical };
        root.Children.Add(SectionTitle("Центр управления", "быстрые действия Windows"));
        root.Children.Add(BuildCcuSummaryCard());

        // ---------- quick tiles ----------
        var tiles = new Grid();
        for (int i = 0; i < 3; i++) tiles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var tw = BuildCtrlTile(CtrlKind.Wifi, Icons.Wifi, "Wi‑Fi");
        var tb = BuildCtrlTile(CtrlKind.Bluetooth, Icons.Bluetooth, "Bluetooth");
        var ta = BuildCtrlTile(CtrlKind.Airplane, Icons.Airplane, "Авиарежим");
        tw.Margin = new Thickness(0, 0, 8, 0);
        tb.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(tw, 0); Grid.SetColumn(tb, 1); Grid.SetColumn(ta, 2);
        tiles.Children.Add(tw); tiles.Children.Add(tb); tiles.Children.Add(ta);
        root.Children.Add(tiles);

        // ---------- volume ----------
        root.Children.Add(Spacer(12));
        root.Children.Add(SectionTitle("Звук", "громкость и устройства"));
        var sp = new StackPanel { Orientation = Orientation.Vertical };
        var vhead = new Grid { Margin = new Thickness(2, 0, 2, 0) };
        var vl = Ui.Text("Громкость", 12.5, t.TextBrush, FontWeights.SemiBold);
        _dyn.VolValue = Ui.Text("—", 12, t.SubBrush, FontWeights.SemiBold, Ui.DisplayFont);
        _dyn.VolValue.HorizontalAlignment = HorizontalAlignment.Right;
        vhead.Children.Add(vl);
        vhead.Children.Add(_dyn.VolValue);
        sp.Children.Add(vhead);
        var vrow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        _dyn.MuteIcon = Icons.Make(Icons.Volume, 18, t.TextBrush);
        _dyn.MuteBox = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(11), Background = t.InnerBrush,
            BorderBrush = t.BorderBrush, BorderThickness = new Thickness(1), Child = _dyn.MuteIcon,
            Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        _dyn.MuteBox.MouseLeftButtonDown += (_, e) => { _dyn.MuteBox.RenderTransform = new ScaleTransform(0.92, 0.92); e.Handled = true; };
        _dyn.MuteBox.MouseLeftButtonUp += (_, e) =>
        {
            _dyn.MuteBox.RenderTransform = Transform.Identity;
            if (_dyn.MuteBox.IsMouseOver) { _c.Audio.ToggleMute(); UpdateControlDynamic(force: true); }
            e.Handled = true;
        };
        vrow.Children.Add(_dyn.MuteBox);
        _dyn.VolSlider = new MiniSlider
        {
            Width = 342, Minimum = 0, Maximum = 100, Value = Math.Round(audio.Volume * 100),
            IsHitTestVisible = audio.Available, Opacity = audio.Available ? 1.0 : 0.45,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _dyn.VolSlider.SetBrushes(t.TrackBrush, t.AccentBrush, t.TextBrush);
        _dyn.VolSlider.ValueChanged += v =>
        {
            _c.Audio.SetVolume((float)(v / 100.0));
            if (_dyn.VolValue != null) _dyn.VolValue.Text = $"{Math.Round(v):0}%";
        };
        vrow.Children.Add(_dyn.VolSlider);
        sp.Children.Add(vrow);
        if (!audio.Available)
        {
            _dyn.AudioHint = Ui.Text("Аудиовыход не найден — громкость недоступна", 11, t.SubBrush, FontWeights.Medium);
            _dyn.AudioHint.Margin = new Thickness(2, 4, 0, 0);
            sp.Children.Add(_dyn.AudioHint);
        }
        AppendAudioRoutingSummary(sp);
        _dyn.AudioPanel = Panel(sp, 16, new Thickness(12, 10, 12, 10));
        root.Children.Add(_dyn.AudioPanel);

        // ---------- brightness ----------
        root.Children.Add(Spacer(10));
        root.Children.Add(SectionTitle("Экран", "яркость встроенного дисплея", tb => _dyn.BrightSub = tb));
        var bp = new StackPanel { Orientation = Orientation.Vertical };
        var bhead = new Grid { Margin = new Thickness(2, 0, 2, 0) };
        var bl = Ui.Text("Яркость", 12.5, t.TextBrush, FontWeights.SemiBold);
        _dyn.BrightValue = Ui.Text("—", 12, t.SubBrush, FontWeights.SemiBold, Ui.DisplayFont);
        _dyn.BrightValue.HorizontalAlignment = HorizontalAlignment.Right;
        bhead.Children.Add(bl);
        bhead.Children.Add(_dyn.BrightValue);
        bp.Children.Add(bhead);
        _dyn.BrightSlider = new MiniSlider
        {
            Width = 364, Minimum = 0, Maximum = 100, Value = cc.Brightness,
            Margin = new Thickness(-8, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
        };
        _dyn.BrightSlider.SetBrushes(t.TrackBrush, t.AccentBrush, t.TextBrush);
        _dyn.BrightSlider.ValueChanged += v =>
        {
            _ccBrightTouchedAt = DateTime.UtcNow;
            _c.Control.SetBrightness((int)Math.Round(v));
            if (_dyn.BrightValue != null) _dyn.BrightValue.Text = $"{Math.Round(v):0}%";
        };
        bp.Children.Add(_dyn.BrightSlider);
        _dyn.BrightHint = Ui.Text("Яркость недоступна на этом дисплее", 11, t.SubBrush, FontWeights.Medium);
        _dyn.BrightHint.Margin = new Thickness(2, 4, 0, 0);
        _dyn.BrightHint.Visibility = cc.BrightnessSupported ? Visibility.Collapsed : Visibility.Visible;
        bp.Children.Add(_dyn.BrightHint);
        _dyn.BrightPanel = Panel(bp, 16, new Thickness(12, 10, 12, 10));
        root.Children.Add(_dyn.BrightPanel);

        // ---------- power mode ----------
        root.Children.Add(Spacer(10));
        root.Children.Add(SectionTitle("Режим работы", "MECHREVO Control Center и схема Windows", tb => _dyn.PowerSub = tb));
        var pg = new Grid();
        for (int i = 0; i < 3; i++) pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        (PowerMode Mode, string Label)[] modes = { (PowerMode.Saver, "Экономия"), (PowerMode.Balanced, "Баланс"), (PowerMode.Performance, "Производительность") };
        for (int i = 0; i < modes.Length; i++)
        {
            var mode = modes[i].Mode;
            var lab = Ui.Text(modes[i].Label, 11.5, t.TextBrush, FontWeights.SemiBold);
            lab.TextAlignment = TextAlignment.Center;
            lab.TextTrimming = TextTrimming.None;
            var chip = new Border
            {
                CornerRadius = new CornerRadius(11), Padding = new Thickness(4, 9, 4, 9), Child = lab,
                Cursor = Cursors.Hand, BorderThickness = new Thickness(1), BorderBrush = t.BorderBrush,
                Background = t.InnerBrush, RenderTransformOrigin = new Point(0.5, 0.5),
                Margin = new Thickness(i == 0 ? 0 : 4, 0, i == 2 ? 0 : 4, 0),
            };
            chip.MouseEnter += (_, _) => { chip.Tag = "hover"; StylePowerChip(mode); };
            chip.MouseLeave += (_, _) => { chip.RenderTransform = Transform.Identity; chip.Tag = null; StylePowerChip(mode); };
            chip.MouseLeftButtonDown += (_, e) => { chip.RenderTransform = new ScaleTransform(0.96, 0.96); e.Handled = true; };
            chip.MouseLeftButtonUp += (_, e) =>
            {
                chip.RenderTransform = Transform.Identity;
                if (!chip.IsMouseOver) return;
                // Прямое управление MECHREVO Control Center: Экономия→Офис(0), Баланс→Баланс(1), Производительность→Турбо(2).
                // Режим CCU подтверждается по Fan/Status; схема Windows остаётся запасным путём,
                // когда штатный центр недоступен.
                int ccuMode = mode switch { PowerMode.Saver => 0, PowerMode.Balanced => 1, _ => 2 };
                if (_c.Ccu.Snapshot.Connected)
                {
                    SelectCcuMode(ccuMode);
                }
                else
                {
                    _c.Control.SetPowerMode(mode);
                    RefreshCcuUi();
                }
                e.Handled = true;
            };
            _powerChips[mode] = chip;
            _powerLabels[mode] = lab;
            Grid.SetColumn(chip, i);
            pg.Children.Add(chip);
        }
        root.Children.Add(Panel(pg, 16, new Thickness(10, 10, 10, 10)));

        // ---------- quick toggles ----------
        root.Children.Add(Spacer(10));
        root.Children.Add(SectionTitle("Быстрые действия", ""));
        var dndG = new Grid();
        dndG.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dndG.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var dndStack = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var dndTitle = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var moon = Icons.Make(Icons.Moon, 14, t.TextBrush);
        moon.Margin = new Thickness(0, 0, 6, 0);
        dndTitle.Children.Add(moon);
        dndTitle.Children.Add(Ui.Text("Не беспокоить", 12.5, t.TextBrush, FontWeights.SemiBold));
        dndStack.Children.Add(dndTitle);
        var dndDesc = Ui.Text("Не показывать уведомления в острове и скрывать системные", 11, t.SubBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None);
        dndDesc.Margin = new Thickness(0, 2, 0, 0);
        dndStack.Children.Add(dndDesc);
        dndG.Children.Add(dndStack);
        var dndSw = new ToggleSwitch();
        dndSw.SetBrushes(t.TrackBrush, t.AccentBrush, t.Brush(ThemeRuntime.Mix(t.Text, t.Subtext, 0.5)), t.OnAccentBrush);
        dndSw.SetInitial(s.DoNotDisturb);
        dndSw.Toggled += v => { try { _c.SetDnd(v); } catch (Exception ex) { Log.Error("Не беспокоить", ex); } };
        Grid.SetColumn(dndSw, 1);
        dndG.Children.Add(dndSw);
        _dyn.DndToggle = dndSw;
        var dndPanel = Panel(dndG, 14, new Thickness(13, 9, 12, 9), t.Brush(ThemeRuntime.WithAlpha(t.Inner, (t.Inner.A / 255.0) * 0.75)));
        dndPanel.Margin = new Thickness(0, 0, 0, 8);
        root.Children.Add(dndPanel);

        // lock (two-step confirmation)
        var lockRow = new Grid();
        lockRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        lockRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var lockInfo = Ui.Text("Блокировка ПК", 11.5, t.SubBrush, FontWeights.Medium);
        lockInfo.VerticalAlignment = VerticalAlignment.Center;
        lockRow.Children.Add(lockInfo);
        var lockStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var lockIcon = Icons.Make(Icons.Lock, 14, t.TextBrush);
        lockIcon.Margin = new Thickness(0, 0, 7, 0);
        lockStack.Children.Add(lockIcon);
        _dyn.LockLabel = Ui.Text(_ccLockDefault, 12, t.TextBrush, FontWeights.SemiBold);
        lockStack.Children.Add(_dyn.LockLabel);
        var lockBtn = Ui.Pressable(lockStack, () =>
        {
            var now = DateTime.UtcNow;
            if (now < _lockArmedUntil)
            {
                _lockArmedUntil = default;
                _c.Control.LockWorkStation();
                return;
            }
            _lockArmedUntil = now.AddSeconds(3.5);
            UpdateControlDynamic(force: true);
        }, t.InnerBrush, t.TrackBrush, 11, new Thickness(12, 9, 12, 9), t.BorderBrush, 1);
        Grid.SetColumn(lockBtn, 1);
        lockRow.Children.Add(lockBtn);
        root.Children.Add(lockRow);

        UpdateControlDynamic(force: true);
        return root;
    }

    private Border BuildCtrlTile(CtrlKind kind, string iconData, string title)
    {
        var t = T;
        var tile = new CtrlTile { Kind = kind };
        tile.Icon = Icons.Make(iconData, 18, t.TextBrush);
        tile.IconBox = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(10), Background = t.TrackBrush,
            HorizontalAlignment = HorizontalAlignment.Left, Child = tile.Icon,
        };
        tile.Title = Ui.Text(title, 12, t.TextBrush, FontWeights.SemiBold);
        tile.Title.Margin = new Thickness(0, 7, 0, 0);
        tile.Sub = Ui.Text("…", 10.5, t.SubBrush, FontWeights.Medium);
        tile.Sub.Margin = new Thickness(0, 1, 0, 0);
        var sp = new StackPanel { Orientation = Orientation.Vertical };
        sp.Children.Add(tile.IconBox);
        sp.Children.Add(tile.Title);
        sp.Children.Add(tile.Sub);
        tile.Box = new Border
        {
            CornerRadius = new CornerRadius(16), Padding = new Thickness(10, 10, 8, 9), Child = sp,
            Cursor = Cursors.Hand, BorderThickness = new Thickness(1), BorderBrush = t.BorderBrush,
            Background = t.InnerBrush, SnapsToDevicePixels = true, RenderTransformOrigin = new Point(0.5, 0.5),
        };
        tile.Box.MouseEnter += (_, _) => { tile.Hover = true; StyleCtrlTile(tile); };
        tile.Box.MouseLeave += (_, _) => { tile.Hover = false; tile.Box.RenderTransform = Transform.Identity; StyleCtrlTile(tile); };
        tile.Box.MouseLeftButtonDown += (_, e) => { tile.Box.RenderTransform = new ScaleTransform(0.96, 0.96); e.Handled = true; };
        tile.Box.MouseLeftButtonUp += (_, e) =>
        {
            tile.Box.RenderTransform = Transform.Identity;
            if (tile.Box.IsMouseOver) OnCtrlTileClick(tile);
            e.Handled = true;
        };
        _ctrlTiles.Add(tile);
        return tile.Box;
    }

    private void OnCtrlTileClick(CtrlTile tile)
    {
        var cc = _c.Control;
        if (tile.Kind == CtrlKind.Wifi)
        {
            // Плитка Wi‑Fi открывает список сетей и параметры подключения; радиомодуль случайным кликом не выключаем.
            _airArmedUntil = default;
            OpenWifiView();
            return;
        }
        if (tile.Kind == CtrlKind.Bluetooth)
        {
            // Плитка Bluetooth открывает сопряжённые устройства и параметры адаптера; радиомодуль случайным кликом не выключаем.
            _airArmedUntil = default;
            OpenBtView();
            return;
        }
        if (cc.RadioBusy) return;
        switch (tile.Kind)
        {
            case CtrlKind.Airplane:
                if (!cc.WifiAvailable && !cc.BluetoothAvailable) return;
                bool airOn = IsAirplaneOn();
                if (!airOn && DateTime.UtcNow >= _airArmedUntil)
                {
                    // случайное нажатие не должно отключать сеть — просим подтвердить
                    _airArmedUntil = DateTime.UtcNow.AddSeconds(3.5);
                    UpdateControlDynamic(force: true);
                    return;
                }
                _airArmedUntil = default;
                _ = cc.ToggleAirplaneAsync();
                break;
        }
        UpdateControlDynamic(force: true);
    }

    private bool IsAirplaneOn()
    {
        var cc = _c.Control;
        bool wifiOff = !cc.WifiAvailable || (!cc.WifiOn && cc.WifiKnown);
        bool btOff = !cc.BluetoothAvailable || (!cc.BluetoothOn && cc.BluetoothKnown);
        return wifiOff && btOff && (cc.WifiAvailable || cc.BluetoothAvailable);
    }

    private void StyleCtrlTile(CtrlTile tile)
    {
        var t = T;
        var cc = _c.Control;
        bool avail = tile.Kind switch
        {
            CtrlKind.Wifi => cc.WifiAvailable,
            CtrlKind.Bluetooth => cc.BluetoothAvailable,
            _ => cc.WifiAvailable || cc.BluetoothAvailable,
        };
        bool active = tile.Kind switch
        {
            CtrlKind.Wifi => cc.WifiOn,
            CtrlKind.Bluetooth => cc.BluetoothOn,
            _ => IsAirplaneOn(),
        };
        bool armed = tile.Kind == CtrlKind.Airplane && DateTime.UtcNow < _airArmedUntil && !active;

        if (avail && active)
        {
            tile.Box.Background = t.AccentBrush;
            tile.Box.BorderBrush = t.AccentBrush;
            tile.IconBox.Background = A(t.OnAccent, 0.16);
            tile.Icon.Fill = t.OnAccentBrush;
            tile.Title.Foreground = t.OnAccentBrush;
            tile.Sub.Foreground = A(t.OnAccent, 0.78);
        }
        else if (avail && armed)
        {
            tile.Box.Background = A(t.Accent, 0.22);
            tile.Box.BorderBrush = t.AccentBrush;
            tile.IconBox.Background = A(t.Accent, 0.22);
            tile.Icon.Fill = t.AccentBrush;
            tile.Title.Foreground = t.AccentBrush;
            tile.Sub.Foreground = t.AccentBrush;
        }
        else
        {
            tile.Box.Background = tile.Hover && avail ? t.TrackBrush : t.InnerBrush;
            tile.Box.BorderBrush = avail ? t.BorderBrush : A(t.Text, 0.06);
            tile.IconBox.Background = t.TrackBrush;
            tile.Icon.Fill = avail ? t.TextBrush : t.SubBrush;
            tile.Title.Foreground = avail ? t.TextBrush : t.SubBrush;
            tile.Sub.Foreground = t.SubBrush;
        }
        tile.Box.Opacity = avail ? 1.0 : 0.6;
        tile.Box.Cursor = avail ? Cursors.Hand : Cursors.Arrow;
    }

    private PowerMode? CcuPowerMode(CcuSnapshot s)
    {
        if (!s.Connected || !s.HasFanStatus) return null;
        return s.OperatingMode switch
        {
            0 => PowerMode.Saver,
            1 => PowerMode.Balanced,
            2 => PowerMode.Performance,
            _ => null, // «Пользовательский» режим не подсвечиваем ни одним из трёх чипов
        };
    }

    private static int CcuModeToPower(int ccuMode) => ccuMode == 0 ? 0 : ccuMode == 1 ? 1 : ccuMode == 2 ? 2 : -1;

    private void StylePowerChip(PowerMode mode)
    {
        if (!_powerChips.TryGetValue(mode, out var chip) || !_powerLabels.TryGetValue(mode, out var label)) return;
        var t = T;
        var cs = _c.Ccu.Snapshot;
        PowerMode? ccuPower = CcuPowerMode(cs);
        bool active;
        if (ccuPower.HasValue) active = ccuPower.Value == mode;
        else if (cs.Connected && cs.HasFanStatus) active = false; // «Пользовательский» режим CCU
        else active = _c.Control.ActivePower == mode;
        bool pending = cs.Connected && cs.PendingMode >= 0 && CcuModeToPower(cs.PendingMode) == (int)mode;
        bool hover = chip.Tag as string == "hover";
        if (active)
        {
            chip.Background = t.AccentBrush;
            chip.BorderBrush = t.AccentBrush;
            label.Foreground = t.OnAccentBrush;
        }
        else if (pending)
        {
            chip.Background = A(t.Accent, 0.16);
            chip.BorderBrush = t.AccentBrush;
            label.Foreground = t.AccentBrush;
        }
        else
        {
            chip.Background = hover ? t.TrackBrush : t.InnerBrush;
            chip.BorderBrush = t.BorderBrush;
            label.Foreground = t.TextBrush;
        }
    }

    private string _ctrlStyleSig = "";

    private void UpdateControlDynamic(bool force = false)
    {
        try
        {
            if (!force && (!_expanded || _alertViewItem != null || _tab != (int)TabId.Control)) return;
            if (_dyn.VolSlider == null && _dyn.BrightSlider == null && _ctrlTiles.Count == 0 && _dyn.VenRadar == null && _dyn.CcuSummaryMode == null) return;

            var t = T;
            var cc = _c.Control;
            var audio = _c.Audio;
            var ccu = _c.Ccu.Snapshot;
            var now = DateTime.UtcNow;
            bool audioOk = audio.Available;
            // Громкость/mute читаем один раз за тик (а не по несколько COM-вызовов).
            float volRaw = audioOk ? audio.Volume : 0f;
            bool muted = audioOk && (audio.IsMuted || volRaw <= 0.001);
            int volPct = (int)Math.Round(volRaw * 100);

            // tiles: тексты меняем только при отличии
            foreach (var tile in _ctrlTiles)
            {
                switch (tile.Kind)
                {
                    case CtrlKind.Wifi:
                        SetText(tile.Sub, !cc.WifiAvailable
                            ? (cc.RadioReady ? "недоступно" : "…")
                            : cc.RadioBusy ? "…" : cc.WifiOn ? (string.IsNullOrWhiteSpace(cc.WifiName) ? "Включён" : cc.WifiName) : "Выключен");
                        break;
                    case CtrlKind.Bluetooth:
                        SetText(tile.Sub, !cc.BluetoothAvailable
                            ? (cc.RadioReady ? "недоступно" : "…")
                            : cc.RadioBusy ? "…" : cc.BluetoothOn ? "Включён" : "Выключен");
                        break;
                    case CtrlKind.Airplane:
                        SetText(tile.Sub, cc.RadioBusy ? "…" : (now < _airArmedUntil && !IsAirplaneOn()) ? "нажмите ещё раз" : IsAirplaneOn() ? "Включён" : "Выключен");
                        break;
                }
            }

            // volume
            if (_dyn.VolSlider != null)
            {
                if (!_dyn.VolSlider.IsDragging)
                {
                    double vol = audioOk ? volPct : 0;
                    if (Math.Abs(_dyn.VolSlider.Value - vol) > 0.01) _dyn.VolSlider.Value = vol;
                    SetText(_dyn.VolValue, audioOk ? $"{vol:0}%" : "—");
                }
                if (_dyn.VolSlider.IsHitTestVisible != audioOk) _dyn.VolSlider.IsHitTestVisible = audioOk;
                SetOpacity(_dyn.VolSlider, audioOk ? 1.0 : 0.45);
            }

            // brightness (WMI задаёт яркость напрямую; CCU подтверждает и синхронизирует значение)
            if (_dyn.BrightSlider != null)
            {
                bool holding = _dyn.BrightSlider.IsDragging || (now - _ccBrightTouchedAt).TotalMilliseconds < 1200;
                int shown = cc.Brightness;
                if (holding) shown = (int)Math.Round(_dyn.BrightSlider.Value);
                else if (ccu.HasDeviceSwitch && ccu.DeviceSwitchUpdatedUtc > _ccBrightTouchedAt && ccu.ScreenBrightness >= 0) shown = ccu.ScreenBrightness;
                if (!holding && Math.Abs(_dyn.BrightSlider.Value - shown) > 0.01)
                {
                    _dyn.BrightSlider.Value = shown;
                }
                SetText(_dyn.BrightValue, cc.BrightnessSupported || ccu.HasDeviceSwitch ? $"{shown}%" : "н/д");
                bool brightOk = cc.BrightnessSupported;
                if (_dyn.BrightSlider.IsHitTestVisible != brightOk) _dyn.BrightSlider.IsHitTestVisible = brightOk;
                SetOpacity(_dyn.BrightSlider, brightOk ? 1.0 : 0.45);
                if (_dyn.BrightHint != null)
                {
                    var hv = brightOk ? Visibility.Collapsed : Visibility.Visible;
                    if (_dyn.BrightHint.Visibility != hv) _dyn.BrightHint.Visibility = hv;
                }
                SetText(_dyn.BrightSub, ccu.Connected && ccu.HasDeviceSwitch ? "яркость дисплея · синхронизация с MECHREVO" : "яркость встроенного дисплея");
            }

            // power chips (прямое управление MECHREVO Control Center, схема Windows — только запасной путь)
            if (_dyn.PowerSub != null)
            {
                bool ccuPending = ccu.Connected && ccu.PendingMode >= 0;
                bool ccuErr = ccu.ModeError.Length > 0 && ccu.ModeErrorAtUtc != default && (now - ccu.ModeErrorAtUtc).TotalSeconds < 12;
                if (ccuPending)
                {
                    SetText(_dyn.PowerSub, "MECHREVO Control Center · применение…");
                    SetFg(_dyn.PowerSub, t.AccentBrush);
                }
                else if (ccuErr && ccu.Connected)
                {
                    SetText(_dyn.PowerSub, ccu.ModeError + " — нажмите ещё раз");
                    SetFg(_dyn.PowerSub, t.AccentBrush);
                }
                else if (ccu.Connected && ccu.HasFanStatus)
                {
                    SetText(_dyn.PowerSub, "MECHREVO Control Center");
                    SetFg(_dyn.PowerSub, t.SubBrush);
                }
                else if (ccu.Connected)
                {
                    SetText(_dyn.PowerSub, "MECHREVO Control Center · подключение…");
                    SetFg(_dyn.PowerSub, t.SubBrush);
                }
                else
                {
                    SetText(_dyn.PowerSub, "схема электропитания Windows");
                    SetFg(_dyn.PowerSub, t.SubBrush);
                }
            }

            // Стили плиток/чипов/кнопки mute пересобираем только при смене состояния (hover обрабатывается точечно).
            string styleSig = $"{(now < _airArmedUntil)}|{cc.WifiAvailable}|{cc.WifiOn}|{cc.BluetoothAvailable}|{cc.BluetoothOn}|{cc.RadioReady}|{IsAirplaneOn()}|{cc.ActivePower}|{audioOk}|{muted}|{ccu.Connected}|{ccu.HasFanStatus}|{ccu.OperatingMode}|{ccu.PendingMode}";
            if (force || styleSig != _ctrlStyleSig)
            {
                _ctrlStyleSig = styleSig;
                foreach (var tile in _ctrlTiles) StyleCtrlTile(tile);
                if (_dyn.MuteBox != null && _dyn.MuteIcon != null)
                {
                    SetBg(_dyn.MuteBox, muted ? t.AccentBrush : t.InnerBrush);
                    SetBorder(_dyn.MuteBox, muted ? t.AccentBrush : t.BorderBrush);
                    SetFill(_dyn.MuteIcon, muted ? t.OnAccentBrush : t.TextBrush);
                    SetGeo(_dyn.MuteIcon, muted ? Icons.VolumeOff : Icons.Volume);
                    SetOpacity(_dyn.MuteBox, audioOk ? 1.0 : 0.45);
                    var cur = audioOk ? Cursors.Hand : Cursors.Arrow;
                    if (!ReferenceEquals(_dyn.MuteBox.Cursor, cur)) _dyn.MuteBox.Cursor = cur;
                }
                foreach (var kv in _powerChips) StylePowerChip(kv.Key);
            }

            // маршрут звука (выход/вход) в сводке раздела «Звук»
            UpdateAudioSummaryDynamic();

            // DND
            if (_dyn.DndToggle != null && _dyn.DndToggle.IsChecked != _c.Settings.DoNotDisturb)
                _dyn.DndToggle.SetInitial(_c.Settings.DoNotDisturb);

            // lock button (two-step)
            SetText(_dyn.LockLabel, now < _lockArmedUntil ? "Нажмите ещё раз…" : _ccLockDefault);

            // MECHREVO: сводка и дашборд
            UpdateVendorDynamic();
        }
        catch (Exception ex) { Log.Error("Центр управления: интерфейс", ex); }
    }
}
