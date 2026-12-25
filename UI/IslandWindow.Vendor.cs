using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using TopIsland.Services;

namespace TopIsland.UI;

public sealed partial class IslandWindow
{
    private static readonly (int Mode, string Label)[] CcuModeList = { (0, "Офис"), (1, "Баланс"), (2, "Турбо"), (3, "Пользовательский") };

    private bool _ctrlVendorOpen;
    private readonly Dictionary<int, Border> _ccuModeChips = new();
    private readonly Dictionary<int, TextBlock> _ccuModeLabels = new();
    private readonly Dictionary<int, Border> _ccuModeBadges = new();
    private readonly List<(string Root, double UsedGb, double TotalGb, double Pct)> _ccuDiskCache = new();
    private DateTime _ccuDiskAt = DateTime.MinValue;

    private static string CcuModeName(int mode) => mode switch
    {
        0 => "Офис",
        1 => "Баланс",
        2 => "Турбо",
        3 => "Пользовательский",
        _ => "—",
    };

    // ================= MECHREVO: СВОДКА В ЦЕНТРЕ УПРАВЛЕНИЯ =================

    private FrameworkElement BuildCcuSummaryCard()
    {
        var t = T;
        var ven = new Grid();
        ven.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ven.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ven.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconBox = new Border
        {
            Width = 38, Height = 38, CornerRadius = new CornerRadius(12), Background = A(t.Accent, 0.16),
            Child = Icons.Make(Icons.Fan, 20, t.AccentBrush), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 11, 0), IsHitTestVisible = false,
        };
        ven.Children.Add(iconBox);

        var info = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        info.Children.Add(Ui.Text("MECHREVO · KUANGSHI Series", 10.5, t.SubBrush, FontWeights.SemiBold));
        _dyn.CcuSummaryMode = Ui.Text("Режим…", 14.5, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        _dyn.CcuSummaryMode.Margin = new Thickness(0, 1, 0, 0);
        info.Children.Add(_dyn.CcuSummaryMode);
        _dyn.CcuSummarySub = Ui.Text("…", 11, t.SubBrush, FontWeights.Medium);
        _dyn.CcuSummarySub.Margin = new Thickness(0, 1, 6, 0);
        info.Children.Add(_dyn.CcuSummarySub);
        Grid.SetColumn(info, 1);
        ven.Children.Add(info);

        var btnStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        btnStack.Children.Add(Ui.Text("Дашборд", 12, t.AccentBrush, FontWeights.SemiBold));
        var ch = Icons.Make(Icons.ChevronRight, 15, t.AccentBrush);
        ch.Margin = new Thickness(1, 0, 0, 0);
        btnStack.Children.Add(ch);
        var btn = Ui.Pressable(btnStack, OpenVendorView, A(t.Accent, 0.14), A(t.Accent, 0.26), 11, new Thickness(11, 9, 7, 9), A(t.Accent, 0.28), 1);
        Grid.SetColumn(btn, 2);
        ven.Children.Add(btn);

        var card = Panel(ven, 16, new Thickness(11, 10, 10, 10));
        card.Margin = new Thickness(0, 0, 0, 12);
        card.Cursor = Cursors.Hand;
        card.MouseLeftButtonUp += (_, e) => { if (card.IsMouseOver) { OpenVendorView(); e.Handled = true; } };
        return card;
    }

    /// <summary>Прямое переключение режима MECHREVO из любого места острова с подтверждением по Fan/Status.</summary>
    private bool SelectCcuMode(int mode)
    {
        var s = _c.Ccu.Snapshot;
        if (!s.Connected)
        {
            RefreshCcuUi();
            return false;
        }
        bool sent = _c.Ccu.SelectMode(mode, Math.Max(0, s.CustomProfileIndex));
        _c.Ccu.RequestStatus();
        RefreshCcuUi();
        return sent;
    }

    /// <summary>Обновляет видимые элементы выбора режима после ответа CCU или действия пользователя.</summary>
    private void RefreshCcuUi()
    {
        if (!_expanded || _alertViewItem != null) return;
        if (_tab == (int)TabId.Control) UpdateControlDynamic(force: true);
        else if (_tab == (int)TabId.Home) UpdateHomePerformanceDynamic();
    }

    private void OpenVendorView()
    {
        ResetWifiView();
        ResetBtView();
        ResetAudioView();
        _ctrlVendorOpen = true;
        _c.Ccu.RequestStatus();
        RefreshCardBody(force: true);
        MeasureCardNow();
        try { _bodyScroll.ScrollToTop(); } catch { }
    }

    private void CloseVendorView()
    {
        _ctrlVendorOpen = false;
        RefreshCardBody(force: true);
        MeasureCardNow();
        try { _bodyScroll.ScrollToTop(); } catch { }
    }

    // ================= MECHREVO: ДАШБОРД ЦЕНТРА УПРАВЛЕНИЯ =================

    private FrameworkElement BuildVendorView()
    {
        var t = T;
        var ccu = _c.Ccu;
        var s = ccu.Snapshot;
        _ccuModeChips.Clear();
        _ccuModeLabels.Clear();
        _ccuModeBadges.Clear();
        _venChipSigValid = false;
        _dyn.VenDisks.Clear();

        var root = new StackPanel { Orientation = Orientation.Vertical };

        // ---- верхняя строка: назад + название + связь ----
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var backSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var backIcon = Icons.Make(Icons.ChevronLeft, 16, t.TextBrush);
        backIcon.Margin = new Thickness(0, 0, 1, 0);
        backSp.Children.Add(backIcon);
        backSp.Children.Add(Ui.Text("Назад", 12, t.TextBrush, FontWeights.SemiBold));
        var back = Ui.Pressable(backSp, CloseVendorView, t.InnerBrush, t.TrackBrush, 11, new Thickness(6, 8, 12, 8), t.BorderBrush, 1);
        back.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(back);

        var titleSp = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
        titleSp.Children.Add(Ui.Text("MECHREVO", 14.5, t.TextBrush, FontWeights.Bold, Ui.DisplayFont));
        titleSp.Children.Add(Ui.Text("KUANGSHI Series · центр управления", 10.5, t.SubBrush, FontWeights.Medium));
        Grid.SetColumn(titleSp, 1);
        top.Children.Add(titleSp);

        _dyn.VenConn = Ui.Text("…", 10.5, t.SubBrush, FontWeights.SemiBold);
        _dyn.VenConnDot = new Ellipse { Width = 6, Height = 6, Fill = t.SubBrush, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var connSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        connSp.Children.Add(_dyn.VenConnDot);
        connSp.Children.Add(_dyn.VenConn);
        var connPill = new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 5, 10, 5),
            Background = t.InnerBrush, BorderBrush = t.BorderBrush, BorderThickness = new Thickness(1),
            Child = connSp, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
        };
        Grid.SetColumn(connPill, 2);
        top.Children.Add(connPill);
        root.Children.Add(top);

        // ---- радар эффективности + текущий режим ----
        root.Children.Add(Spacer(12));
        var radarSp = new StackPanel { Orientation = Orientation.Vertical };
        _dyn.VenRadar = new RadarChart { Width = 400, Height = 196, HorizontalAlignment = HorizontalAlignment.Center };
        _dyn.VenRadar.SetBrushes(t.AccentBrush, t.SubBrush, A(t.Text, 0.15), t.TextBrush);
        _dyn.VenRadar.SetValues(s.HasFanStatus ? CcuService.RadarFor(s.OperatingMode, s.OverClocking, s.TurboGpuOc, s.FanBoost) : new double[5], animate: false);
        radarSp.Children.Add(_dyn.VenRadar);

        var info = new Grid { Margin = new Thickness(6, 6, 6, 0) };
        info.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        info.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        info.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        info.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _dyn.VenModeBig = Ui.Text("—", 22, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        Grid.SetRow(_dyn.VenModeBig, 0);
        Grid.SetColumn(_dyn.VenModeBig, 0);
        info.Children.Add(_dyn.VenModeBig);

        _dyn.VenTempCpu = Ui.Text("CPU —", 11, t.TextBrush, FontWeights.SemiBold);
        _dyn.VenTempGpu = Ui.Text("GPU —", 11, t.TextBrush, FontWeights.SemiBold);
        var tempSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        tempSp.Children.Add(MakeVenChip(_dyn.VenTempCpu, 0));
        tempSp.Children.Add(MakeVenChip(_dyn.VenTempGpu, 6));
        Grid.SetRow(tempSp, 0);
        Grid.SetColumn(tempSp, 1);
        info.Children.Add(tempSp);

        _dyn.VenModeSub = Ui.Text("", 10.5, t.SubBrush, FontWeights.Medium);
        _dyn.VenModeSub.Margin = new Thickness(0, 3, 0, 0);
        Grid.SetRow(_dyn.VenModeSub, 1);
        Grid.SetColumnSpan(_dyn.VenModeSub, 2);
        info.Children.Add(_dyn.VenModeSub);
        radarSp.Children.Add(info);
        root.Children.Add(Panel(radarSp, 18, new Thickness(6, 6, 6, 12)));

        // ---- выбор режима ----
        root.Children.Add(Spacer(14));
        root.Children.Add(SectionTitle("Выбор режима", "применяется сразу"));
        var mg = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        for (int i = 0; i < CcuModeList.Length; i++)
            mg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < CcuModeList.Length; i++)
        {
            var chip = BuildCcuModeChip(CcuModeList[i].Mode, CcuModeList[i].Label, CcuModeList[i].Mode == 2);
            chip.Margin = new Thickness(i == 0 ? 0 : 3, 0, i == CcuModeList.Length - 1 ? 0 : 3, 4);
            Grid.SetColumn(chip, i);
            mg.Children.Add(chip);
        }
        root.Children.Add(mg);

        // ---- ускорение вентилятора ----
        root.Children.Add(Spacer(8));
        var boostG = new Grid();
        boostG.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        boostG.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var boostSp = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var boostTitle = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var fanIc = Icons.Make(Icons.Fan, 15, t.TextBrush);
        fanIc.Margin = new Thickness(0, 0, 6, 0);
        boostTitle.Children.Add(fanIc);
        boostTitle.Children.Add(Ui.Text("Ускорение вентилятора", 12.5, t.TextBrush, FontWeights.SemiBold));
        boostSp.Children.Add(boostTitle);
        _dyn.VenBoostHint = Ui.Text("Максимальные обороты при высокой нагрузке", 10.5, t.SubBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None);
        _dyn.VenBoostHint.Margin = new Thickness(0, 2, 0, 0);
        boostSp.Children.Add(_dyn.VenBoostHint);
        boostG.Children.Add(boostSp);

        var boostSw = new ToggleSwitch();
        boostSw.SetBrushes(t.TrackBrush, t.AccentBrush, t.Brush(ThemeRuntime.Mix(t.Text, t.Subtext, 0.5)), t.OnAccentBrush);
        boostSw.SetInitial(s.FanBoost);
        boostSw.Toggled += v =>
        {
            var cs = _c.Ccu.Snapshot;
            if (!cs.Connected || !cs.HasFanStatus || !cs.FanBoostSupported)
            {
                boostSw.SetInitial(cs.FanBoost);
                return;
            }
            _c.Ccu.SetFanBoost(v);
        };
        Grid.SetColumn(boostSw, 1);
        boostG.Children.Add(boostSw);
        _dyn.VenBoostToggle = boostSw;
        root.Children.Add(Panel(boostG, 14, new Thickness(13, 9, 12, 9), t.Brush(ThemeRuntime.WithAlpha(t.Inner, (t.Inner.A / 255.0) * 0.75))));

        // ---- нагрузка: процессор, графика, память ----
        root.Children.Add(Spacer(14));
        root.Children.Add(SectionTitle("Нагрузка", "живая телеметрия"));
        var loadSp = new StackPanel { Orientation = Orientation.Vertical };
        loadSp.Children.Add(BuildVenMetricRow("Процессор", out var cpuVal, out var cpuSub, out var cpuBar));
        _dyn.VenCpuVal = cpuVal; _dyn.VenCpuSub = cpuSub; _dyn.VenCpuBar = cpuBar;
        var gpuRow = BuildVenMetricRow("Графика", out var gpuVal, out var gpuSub, out var gpuBar);
        gpuRow.Margin = new Thickness(0, 11, 0, 0);
        loadSp.Children.Add(gpuRow);
        _dyn.VenGpuVal = gpuVal; _dyn.VenGpuSub = gpuSub; _dyn.VenGpuBar = gpuBar;
        var ramRow = BuildVenMetricRow("Оперативная память", out var ramVal, out var ramSub, out var ramBar);
        ramRow.Margin = new Thickness(0, 11, 0, 0);
        loadSp.Children.Add(ramRow);
        _dyn.VenRamVal = ramVal; _dyn.VenRamSub = ramSub; _dyn.VenRamBar = ramBar;
        root.Children.Add(Panel(loadSp, 16, new Thickness(13, 11, 13, 12)));

        // ---- накопители ----
        root.Children.Add(Spacer(14));
        root.Children.Add(SectionTitle("Накопитель", "локальные диски"));
        RefreshCcuDisks();
        var diskSp = new StackPanel { Orientation = Orientation.Vertical };
        for (int i = 0; i < _ccuDiskCache.Count; i++)
        {
            var d = _ccuDiskCache[i];
            var rowSp = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, i == 0 ? 0 : 11, 0, 0) };
            var head = new Grid();
            var nm = Ui.Text("Диск " + d.Root, 12.5, t.TextBrush, FontWeights.SemiBold);
            head.Children.Add(nm);
            var val = Ui.Text("", 11.5, t.SubBrush, FontWeights.SemiBold, Ui.DisplayFont);
            val.HorizontalAlignment = HorizontalAlignment.Right;
            head.Children.Add(val);
            rowSp.Children.Add(head);
            var bar = new ProgressBarLite
            {
                Width = 392, HorizontalAlignment = HorizontalAlignment.Left, BarHeight = 5, Margin = new Thickness(0, 5, 0, 0),
                FillBrush = t.AccentBrush, TrackBrush = t.TrackBrush,
            };
            rowSp.Children.Add(bar);
            diskSp.Children.Add(rowSp);
            _dyn.VenDisks.Add(new VenDiskRow { Root = d.Root, Name = nm, Value = val, Bar = bar });
        }
        if (_ccuDiskCache.Count == 0)
            diskSp.Children.Add(Ui.Text("Локальные диски не найдены", 11.5, t.SubBrush, FontWeights.Medium));
        root.Children.Add(Panel(diskSp, 16, new Thickness(13, 11, 13, 12)));

        // ---- вентиляторы ----
        root.Children.Add(Spacer(14));
        root.Children.Add(SectionTitle("Вентиляторы", "обороты и ШИМ"));
        var fg = new Grid();
        fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var f1 = BuildVenFanCell("Вентилятор ЦП", out var fc1, out var fs1);
        _dyn.VenFanCpu = fc1; _dyn.VenFanCpuSub = fs1;
        f1.Margin = new Thickness(0, 0, 4, 0);
        var f2 = BuildVenFanCell("Вентилятор ГП", out var fc2, out var fs2);
        _dyn.VenFanGpu = fc2; _dyn.VenFanGpuSub = fs2;
        f2.Margin = new Thickness(4, 0, 0, 0);
        Grid.SetColumn(f1, 0);
        Grid.SetColumn(f2, 1);
        fg.Children.Add(f1);
        fg.Children.Add(f2);
        root.Children.Add(fg);

        // ---- устройство ----
        root.Children.Add(Spacer(14));
        root.Children.Add(SectionTitle("Устройство", "аппаратная информация"));
        var hwSp = new StackPanel { Orientation = Orientation.Vertical };
        hwSp.Children.Add(BuildVenHwRow("Процессор", out var hwCpu, true)); _dyn.VenHwCpu = hwCpu;
        hwSp.Children.Add(BuildVenHwRow("Графика", out var hwGpu, false)); _dyn.VenHwGpu = hwGpu;
        hwSp.Children.Add(BuildVenHwRow("Память", out var hwMem, false)); _dyn.VenHwMem = hwMem;
        hwSp.Children.Add(BuildVenHwRow("BIOS", out var hwBios, false)); _dyn.VenHwBios = hwBios;
        hwSp.Children.Add(BuildVenHwRow("EC", out var hwEc, false)); _dyn.VenHwEc = hwEc;
        hwSp.Children.Add(BuildVenHwRow("Модель", out var hwModel, false)); _dyn.VenHwModel = hwModel;
        root.Children.Add(Panel(hwSp, 16, new Thickness(13, 10, 13, 11)));

        var foot = Ui.Text("Данные штатного центра управления MECHREVO (GCUService) по локальному каналу", 10, t.SubBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None);
        foot.TextAlignment = TextAlignment.Center;
        foot.Margin = new Thickness(10, 10, 10, 2);
        root.Children.Add(foot);

        return root;
    }

    private Border MakeVenChip(TextBlock tb, double marginLeft)
    {
        var t = T;
        return new Border
        {
            Background = t.TrackBrush, CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 5, 9, 5),
            Child = tb, IsHitTestVisible = false, Margin = new Thickness(marginLeft, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private FrameworkElement BuildVenMetricRow(string title, out TextBlock value, out TextBlock sub, out ProgressBarLite bar)
    {
        var t = T;
        var sp = new StackPanel { Orientation = Orientation.Vertical };
        var head = new Grid();
        head.Children.Add(Ui.Text(title, 12.5, t.TextBrush, FontWeights.SemiBold));
        value = Ui.Text("—", 12.5, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        value.HorizontalAlignment = HorizontalAlignment.Right;
        head.Children.Add(value);
        sp.Children.Add(head);
        bar = new ProgressBarLite
        {
            Width = 392, HorizontalAlignment = HorizontalAlignment.Left, BarHeight = 5, Margin = new Thickness(0, 5, 0, 4),
            FillBrush = t.AccentBrush, TrackBrush = t.TrackBrush,
        };
        sp.Children.Add(bar);
        sub = Ui.Text("нет данных", 10.5, t.SubBrush, FontWeights.Medium);
        sp.Children.Add(sub);
        return sp;
    }

    private Border BuildVenFanCell(string title, out TextBlock value, out TextBlock sub)
    {
        var t = T;
        var sp = new StackPanel { Orientation = Orientation.Vertical };
        sp.Children.Add(Ui.Text(title, 10.5, t.SubBrush, FontWeights.SemiBold));
        value = Ui.Text("—", 16, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        value.Margin = new Thickness(0, 3, 0, 0);
        sp.Children.Add(value);
        sub = Ui.Text("нет данных", 10.5, t.SubBrush, FontWeights.Medium);
        sub.Margin = new Thickness(0, 1, 0, 0);
        sp.Children.Add(sub);
        return Panel(sp, 14, new Thickness(12, 9, 10, 10));
    }

    private FrameworkElement BuildVenHwRow(string key, out TextBlock value, bool first)
    {
        var t = T;
        var g = new Grid { Margin = new Thickness(0, first ? 0 : 7, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var k = Ui.Text(key, 10.5, t.SubBrush, FontWeights.SemiBold);
        k.VerticalAlignment = VerticalAlignment.Top;
        k.Margin = new Thickness(0, 2, 0, 0);
        g.Children.Add(k);
        value = Ui.Text("—", 11, t.TextBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 15);
        value.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(value, 1);
        g.Children.Add(value);
        return g;
    }

    private FrameworkElement BuildCcuModeChip(int mode, string label, bool turbo)
    {
        var t = T;
        var lab = Ui.Text(label, 10.5, t.TextBrush, FontWeights.SemiBold);
        lab.TextAlignment = TextAlignment.Center;
        var chip = new Border
        {
            CornerRadius = new CornerRadius(11), Padding = new Thickness(2, 10, 2, 10), Child = lab,
            Cursor = Cursors.Hand, BorderThickness = new Thickness(1), BorderBrush = t.BorderBrush,
            Background = t.InnerBrush, RenderTransformOrigin = new Point(0.5, 0.5), SnapsToDevicePixels = true,
        };
        chip.MouseEnter += (_, _) => { chip.Tag = "hover"; StyleCcuModeChip(mode); };
        chip.MouseLeave += (_, _) => { chip.RenderTransform = Transform.Identity; chip.Tag = null; StyleCcuModeChip(mode); };
        chip.MouseLeftButtonDown += (_, e) => { chip.RenderTransform = new ScaleTransform(0.96, 0.96); e.Handled = true; };
        chip.MouseLeftButtonUp += (_, e) =>
        {
            chip.RenderTransform = Transform.Identity;
            if (!chip.IsMouseOver) return;
            SelectCcuMode(mode);
            e.Handled = true;
        };
        _ccuModeChips[mode] = chip;
        _ccuModeLabels[mode] = lab;

        var overlay = new Grid();
        overlay.Children.Add(chip);
        if (turbo)
        {
            var badge = new Border
            {
                Background = t.AccentBrush, CornerRadius = new CornerRadius(6), Padding = new Thickness(5, 1, 5, 2),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -7, 0, 0), IsHitTestVisible = false,
                Child = Ui.Text("OC ON", 8, t.OnAccentBrush, FontWeights.Bold),
            };
            overlay.Children.Add(badge);
            _ccuModeBadges[2] = badge;
        }
        return overlay;
    }

    private void StyleCcuModeChip(int mode)
    {
        if (!_ccuModeChips.TryGetValue(mode, out var chip) || !_ccuModeLabels.TryGetValue(mode, out var label)) return;
        var t = T;
        var s = _c.Ccu.Snapshot;
        bool online = s.Connected;
        bool active = online && s.HasFanStatus && s.OperatingMode == mode;
        bool pending = online && s.PendingMode == mode;
        bool hover = online && chip.Tag as string == "hover";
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
            label.Foreground = online ? t.TextBrush : t.SubBrush;
        }
        chip.Opacity = online ? 1.0 : 0.55;
        chip.Cursor = online ? Cursors.Hand : Cursors.Arrow;

        if (_ccuModeBadges.TryGetValue(mode, out var badge))
        {
            bool show = online && s.HasFanStatus && s.TurboGpuOc;
            badge.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            badge.Background = active ? t.OnAccentBrush : t.AccentBrush;
            if (badge.Child is TextBlock bt) bt.Foreground = active ? t.AccentBrush : t.OnAccentBrush;
        }
    }

    private void RefreshCcuDisks()
    {
        _ccuDiskAt = DateTime.UtcNow;
        var list = new List<(string Root, double UsedGb, double TotalGb, double Pct)>();
        try
        {
            foreach (var dr in DriveInfo.GetDrives())
            {
                try
                {
                    if (dr.DriveType != DriveType.Fixed || !dr.IsReady) continue;
                    double total = dr.TotalSize / 1073741824.0;
                    double used = (dr.TotalSize - dr.TotalFreeSpace) / 1073741824.0;
                    if (total <= 0.5) continue;
                    list.Add((dr.Name.TrimEnd('\\'), used, total, used / total * 100.0));
                }
                catch { }
            }
        }
        catch { }
        _ccuDiskCache.Clear();
        _ccuDiskCache.AddRange(list);
    }

    // ================= MECHREVO: ДИНАМИКА =================

    private string _venChipSig = "";
    private bool _venChipSigValid;

    private void UpdateVendorDynamic()
    {
        var t = T;
        var s = _c.Ccu.Snapshot;
        bool on = s.Connected;

        // ---- сводная карточка в основном виде «Центр управления» ----
        if (_dyn.CcuSummaryMode != null)
        {
            if (on && s.HasFanStatus)
                SetText(_dyn.CcuSummaryMode, "Режим «" + CcuModeName(s.OperatingMode) + "»" + (s.FanBoost ? " · ускорение" : ""));
            else
                SetText(_dyn.CcuSummaryMode, on ? "Подключение к центру MECHREVO…" : "Центр MECHREVO недоступен");
            if (_dyn.CcuSummarySub != null)
            {
                if (!on) SetText(_dyn.CcuSummarySub, "Запустите штатный центр управления MECHREVO");
                else if (s.HasCpu)
                    SetText(_dyn.CcuSummarySub, $"CPU {s.CpuTemp:0}° · {s.CpuUsage:0}%" + (s.HasGpu ? $"   GPU {s.GpuTemp:0}° · {s.GpuUsage:0}%" : "") + (s.HasMem ? $"   ОЗУ {s.MemUsage:0}%" : ""));
                else SetText(_dyn.CcuSummarySub, "Ожидание телеметрии…");
            }
        }
        if (_dyn.VenRadar == null) return; // дашборд не открыт

        // ---- связь ----
        bool pendingMode = on && s.PendingMode >= 0;
        bool modeErr = s.ModeError.Length > 0 && s.ModeErrorAtUtc != default && (DateTime.UtcNow - s.ModeErrorAtUtc).TotalSeconds < 12;
        if (_dyn.VenConn != null)
        {
            SetText(_dyn.VenConn, on ? (pendingMode ? "Применение…" : s.HasFanStatus ? "Подключено" : "Подключение…") : "Нет связи");
            SetFg(_dyn.VenConn, on ? t.AccentBrush : t.SubBrush);
        }
        SetFill(_dyn.VenConnDot, on ? t.AccentBrush : t.SubBrush);

        // ---- радар ----
        _dyn.VenRadar.SetValues(on && s.HasFanStatus ? CcuService.RadarFor(s.OperatingMode, s.OverClocking, s.TurboGpuOc, s.FanBoost) : new double[5]);

        // ---- режим ----
        SetText(_dyn.VenModeBig, on ? (s.HasFanStatus ? CcuModeName(s.OperatingMode) : "Ожидание…") : "Нет связи");
        if (_dyn.VenModeSub != null)
        {
            if (!on) { SetText(_dyn.VenModeSub, "Штатный центр MECHREVO не запущен или ещё загружается"); SetFg(_dyn.VenModeSub, t.SubBrush); }
            else if (pendingMode)
            {
                SetText(_dyn.VenModeSub, "Применяется режим «" + CcuModeName(s.PendingMode) + "»…");
                SetFg(_dyn.VenModeSub, t.AccentBrush);
            }
            else if (modeErr)
            {
                SetText(_dyn.VenModeSub, s.ModeError + ". Нажмите режим ещё раз.");
                SetFg(_dyn.VenModeSub, t.AccentBrush);
            }
            else if (!s.HasFanStatus) { SetText(_dyn.VenModeSub, "Запрос состояния режима…"); SetFg(_dyn.VenModeSub, t.SubBrush); }
            else
            {
                string sub = $"Профиль {s.ProfileName} · PL1 {s.CpuPl1:0} Вт · PL2 {s.CpuPl2:0} Вт";
                if (s.TurboGpuOc && s.OperatingMode == 2) sub += $" · GPU OC +{s.GpuCoreOffsetOc:0} МГц";
                SetText(_dyn.VenModeSub, sub);
                SetFg(_dyn.VenModeSub, t.SubBrush);
            }
        }
        string chipSig = $"{on}|{s.HasFanStatus}|{s.OperatingMode}|{s.PendingMode}|{s.OverClocking}|{s.TurboGpuOc}|{s.FanBoost}";
        if (!_venChipSigValid || chipSig != _venChipSig)
        {
            _venChipSig = chipSig;
            _venChipSigValid = true;
            for (int i = 0; i < CcuModeList.Length; i++) StyleCcuModeChip(CcuModeList[i].Mode);
        }

        // ---- температуры ----
        SetText(_dyn.VenTempCpu, s.HasCpu ? $"CPU {s.CpuTemp:0}°" : "CPU —");
        SetText(_dyn.VenTempGpu, s.HasGpu ? $"GPU {s.GpuTemp:0}°" : "GPU —");

        // ---- CPU ----
        SetText(_dyn.VenCpuVal, s.HasCpu ? $"{s.CpuUsage:0}%" : "—");
        _dyn.VenCpuBar?.SetValue(s.HasCpu ? s.CpuUsage / 100.0 : 0);
        if (_dyn.VenCpuSub != null)
        {
            string txt = "нет данных";
            if (s.HasCpu)
            {
                txt = $"{s.CpuTemp:0} °C · {s.CpuFreqMhz:0} МГц";
                if (s.CpuBaseMhz > 0) txt += $" (база {s.CpuBaseMhz:0} МГц)";
                if (s.TjMax > 0) txt += $" · TjMax {s.TjMax:0} °C";
            }
            SetText(_dyn.VenCpuSub, txt);
        }

        // ---- GPU ----
        SetText(_dyn.VenGpuVal, s.HasGpu ? $"{s.GpuUsage:0}%" : "—");
        _dyn.VenGpuBar?.SetValue(s.HasGpu ? s.GpuUsage / 100.0 : 0);
        if (_dyn.VenGpuSub != null)
        {
            string txt = "нет данных";
            if (s.HasGpu)
            {
                txt = $"{s.GpuTemp:0} °C · ядро {s.GpuCoreMhz:0} МГц · память {s.GpuMemMhz:0} МГц";
                if (s.GpuMemMb > 0) txt += $" · {s.GpuMemMb:0} МБ";
                txt += $" · P-state {s.GpuPState:0}";
            }
            SetText(_dyn.VenGpuSub, txt);
        }

        // ---- RAM ----
        SetText(_dyn.VenRamVal, s.HasMem ? $"{s.MemUsage:0}%" : "—");
        _dyn.VenRamBar?.SetValue(s.HasMem ? s.MemUsage / 100.0 : 0);
        SetText(_dyn.VenRamSub, s.HasMem
                ? $"{s.MemUsedGb.ToString("0.0", Ru)} из {s.MemTotalGb.ToString("0.0", Ru)} ГБ"
                : "нет данных");

        // ---- диски ----
        bool diskDue = (DateTime.UtcNow - _ccuDiskAt).TotalSeconds >= 4;
        if (diskDue)
        {
            RefreshCcuDisks();
            // Набор локальных дисков мог измениться (подключили/отключили диск) — тогда строки нужно пересобрать.
            bool changed = _ccuDiskCache.Count != _dyn.VenDisks.Count;
            if (!changed)
            {
                for (int i = 0; i < _ccuDiskCache.Count; i++)
                    if (!string.Equals(_ccuDiskCache[i].Root, _dyn.VenDisks[i].Root, StringComparison.OrdinalIgnoreCase)) { changed = true; break; }
            }
            if (changed)
            {
                _measureCard = true;
                RefreshCardBody(force: true);
                return;
            }
        }
        if (_ccuDiskCache.Count == _dyn.VenDisks.Count)
        {
            for (int i = 0; i < _dyn.VenDisks.Count; i++)
            {
                var row = _dyn.VenDisks[i];
                if (!diskDue && !string.IsNullOrEmpty(row.Value.Text)) continue;
                var d = _ccuDiskCache[i];
                row.Value.Text = $"{d.UsedGb.ToString("0.0", Ru)} / {d.TotalGb.ToString("0.0", Ru)} ГБ · {d.Pct:0}%";
                row.Bar?.SetValue(d.Pct / 100.0);
            }
        }

        // ---- вентиляторы ----
        SetText(_dyn.VenFanCpu, s.HasFan ? $"{s.CpuFanRpm:0} об/мин" : "—");
        SetText(_dyn.VenFanGpu, s.HasFan ? $"{s.GpuFanRpm:0} об/мин" : "—");
        SetText(_dyn.VenFanCpuSub, s.HasFan ? $"ШИМ {s.CpuFanDuty:0}%" + (s.FanBoost ? " · Boost" : "") : "нет данных");
        SetText(_dyn.VenFanGpuSub, s.HasFan ? $"ШИМ {s.GpuFanDuty:0}%" + (s.FanBoost ? " · Boost" : "") : "нет данных");

        // ---- ускорение вентилятора ----
        if (_dyn.VenBoostToggle != null)
        {
            bool can = on && s.HasFanStatus && s.FanBoostSupported;
            if (can && _dyn.VenBoostToggle.IsChecked != s.FanBoost) _dyn.VenBoostToggle.IsChecked = s.FanBoost;
            SetOpacity(_dyn.VenBoostToggle, can ? 1.0 : 0.5);
            var cur = can ? Cursors.Hand : Cursors.Arrow;
            if (!ReferenceEquals(_dyn.VenBoostToggle.Cursor, cur)) _dyn.VenBoostToggle.Cursor = cur;
            if (_dyn.VenBoostToggle.IsHitTestVisible != can) _dyn.VenBoostToggle.IsHitTestVisible = can;
            SetText(_dyn.VenBoostHint, !on ? "Недоступно без связи с центром MECHREVO"
                    : !s.HasFanStatus ? "Ожидание состояния…"
                    : !s.FanBoostSupported ? "Не поддерживается на этом устройстве"
                    : s.FanBoost ? "Включено: вентиляторы работают на максимуме"
                    : "Максимальные обороты при высокой нагрузке");
        }

        // ---- аппаратная информация ----
        if (_dyn.VenHwCpu != null)
        {
            SetText(_dyn.VenHwCpu, s.HasHardware && s.ProcessorInfo.Length > 0 ? s.ProcessorInfo : "—");
            SetText(_dyn.VenHwGpu, s.HasHardware && s.GraphicInfo.Length > 0 ? s.GraphicInfo : "—");
            SetText(_dyn.VenHwMem, s.HasHardware && s.MemoryInfo.Length > 0 ? s.MemoryInfo : "—");
            SetText(_dyn.VenHwBios, s.HasHardware && s.BiosInfo.Length > 0 ? s.BiosInfo : "—");
            SetText(_dyn.VenHwEc, s.HasHardware && s.EcInfo.Length > 0 ? s.EcInfo : "—");
            SetText(_dyn.VenHwModel, s.HasHardware && s.ProductInfo.Length > 0 ? s.ProductInfo : "—");
        }
    }
}
