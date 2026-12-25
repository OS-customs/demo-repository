using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using TopIsland.Services;

namespace TopIsland.UI;

public sealed partial class IslandWindow
{
    private bool _ctrlBtOpen;
    private string _btListSig = "";
    private bool _btBuilding;
    private BtDyn _btDyn = new();
    private readonly List<BtRow> _btRows = new();
    private readonly Dictionary<string, BtRow> _btRowsById = new(StringComparer.Ordinal);

    private sealed class BtDyn
    {
        public TextBlock? StatusTitle, StatusSub, ErrorBanner, EmptyText, ListInfo;
        public Border? ErrorPanel, EmptyPanel, SummaryIconBox, RefreshBtn;
        public ToggleSwitch? RadioToggle;
        public Path? SummaryIcon;
        public TextBlock? AdapterValue, AddressValue, ConnectedValue, PairedValue, ClassicValue, LeValue;
    }

    private sealed class BtRow
    {
        public string Id = "";
        public Border Box = null!;
        public Grid Head = null!;
        public Border IconBox = null!;
        public Path Icon = null!;
        public TextBlock Name = null!, Sub = null!, Err = null!;
        public Path CheckIcon = null!;
        public Border ActionChip = null!, WindowsChip = null!;
        public TextBlock ActionLabel = null!;
        public bool Hover;
        public string StyleSig = "";
    }

    // ================= BLUETOOTH: УСТРОЙСТВА И ПАРАМЕТРЫ ПОДКЛЮЧЕНИЯ =================

    private void OpenBtView()
    {
        ResetWifiView();
        ResetAudioView();
        _ctrlVendorOpen = false;
        _ctrlBtOpen = true;
        RefreshCardBody(force: true);
        MeasureCardNow();
        try { _bodyScroll.ScrollToTop(); } catch { }
        _c.Bt.SetActive(true, _c.Control.BluetoothOn);
        if (_c.Control.BluetoothOn) _c.Bt.RequestRefresh();
    }

    private void CloseBtView()
    {
        _ctrlBtOpen = false;
        _c.Bt.SetActive(false, _c.Control.BluetoothOn);
        RefreshCardBody(force: true);
        MeasureCardNow();
        try { _bodyScroll.ScrollToTop(); } catch { }
    }

    /// <summary>Сброс состояния экрана Bluetooth при уходе с вкладки «Центр управления» или сворачивании карточки.</summary>
    private void ResetBtView()
    {
        if (!_ctrlBtOpen) return;
        _ctrlBtOpen = false;
        _btRows.Clear();
        _btRowsById.Clear();
        try { _c.Bt.SetActive(false, _c.Control.BluetoothOn); } catch { }
    }

    private void RebuildBtPreservingScroll()
    {
        double off = 0;
        try { off = _bodyScroll.VerticalOffset; } catch { }
        RefreshCardBody(force: true);
        try
        {
            _bodyScroll.ScrollToVerticalOffset(off);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { _bodyScroll.ScrollToVerticalOffset(off); } catch { }
            }), DispatcherPriority.Background);
        }
        catch { }
    }

    private FrameworkElement BuildBtView()
    {
        var t = T;
        var cc = _c.Control;
        var bt = _c.Bt;
        _btBuilding = true;
        _btRows.Clear();
        _btRowsById.Clear();
        _btDyn = new BtDyn();
        _btListSig = ComputeBtSig(cc.BluetoothAvailable, cc.BluetoothOn);

        var root = new StackPanel { Orientation = Orientation.Vertical };

        // ---- верхняя строка: назад + название + обновить ----
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var backSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var backIcon = Icons.Make(Icons.ChevronLeft, 16, t.TextBrush);
        backIcon.Margin = new Thickness(0, 0, 1, 0);
        backSp.Children.Add(backIcon);
        backSp.Children.Add(Ui.Text("Назад", 12, t.TextBrush, FontWeights.SemiBold));
        var back = Ui.Pressable(backSp, CloseBtView, t.InnerBrush, t.TrackBrush, 11, new Thickness(6, 8, 12, 8), t.BorderBrush, 1);
        back.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(back);

        var titleSp = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
        titleSp.Children.Add(Ui.Text("Bluetooth", 14.5, t.TextBrush, FontWeights.Bold, Ui.DisplayFont));
        titleSp.Children.Add(Ui.Text("устройства и параметры подключения", 10.5, t.SubBrush, FontWeights.Medium));
        Grid.SetColumn(titleSp, 1);
        top.Children.Add(titleSp);

        var refSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var refIcon = Icons.Make(Icons.Refresh, 14, t.TextBrush);
        refIcon.Margin = new Thickness(0, 0, 6, 0);
        refSp.Children.Add(refIcon);
        refSp.Children.Add(Ui.Text("Обновить", 12, t.TextBrush, FontWeights.SemiBold));
        var refBtn = Ui.Pressable(refSp, () =>
        {
            var c = _c.Control;
            if (c.BluetoothAvailable && c.BluetoothOn) _c.Bt.RequestRefresh();
        }, t.InnerBrush, t.TrackBrush, 11, new Thickness(9, 8, 11, 8), t.BorderBrush, 1);
        refBtn.VerticalAlignment = VerticalAlignment.Center;
        _btDyn.RefreshBtn = refBtn;
        Grid.SetColumn(refBtn, 2);
        top.Children.Add(refBtn);
        root.Children.Add(top);

        // ---- сводка: подключённое устройство + переключатель радиомодуля ----
        root.Children.Add(Spacer(12));
        var summary = new Grid();
        summary.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        summary.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var sumIcon = Icons.Make(Icons.Bluetooth, 21, t.SubBrush);
        _btDyn.SummaryIcon = sumIcon;
        _btDyn.SummaryIconBox = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(13), Background = t.TrackBrush,
            Child = sumIcon, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 11, 0),
            IsHitTestVisible = false,
        };
        summary.Children.Add(_btDyn.SummaryIconBox);

        var sSp = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        _btDyn.StatusTitle = Ui.Text("…", 15, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        _btDyn.StatusSub = Ui.Text("…", 11, t.SubBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 15);
        _btDyn.StatusSub.Margin = new Thickness(0, 2, 0, 0);
        sSp.Children.Add(_btDyn.StatusTitle);
        sSp.Children.Add(_btDyn.StatusSub);
        Grid.SetColumn(sSp, 1);
        summary.Children.Add(sSp);

        if (cc.BluetoothAvailable)
        {
            var sw = new ToggleSwitch();
            sw.SetBrushes(t.TrackBrush, t.AccentBrush, t.Brush(ThemeRuntime.Mix(t.Text, t.Subtext, 0.5)), t.OnAccentBrush);
            sw.SetInitial(cc.BluetoothOn);
            sw.VerticalAlignment = VerticalAlignment.Center;
            sw.Toggled += v =>
            {
                var c = _c.Control;
                if (c.RadioBusy) { if (sw.IsChecked != c.BluetoothOn) sw.SetInitial(c.BluetoothOn); return; }
                if (v != c.BluetoothOn) _ = ToggleBtRadioAsync();
            };
            _btDyn.RadioToggle = sw;
            Grid.SetColumn(sw, 2);
            summary.Children.Add(sw);
        }
        root.Children.Add(Panel(summary, 16, new Thickness(12, 11, 12, 11)));

        // ---- общая ошибка (когда устройство из ошибки не в списке) ----
        _btDyn.ErrorBanner = Ui.Text("", 11, t.AccentBrush, FontWeights.SemiBold, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 15);
        _btDyn.ErrorPanel = Panel(_btDyn.ErrorBanner, 12, new Thickness(12, 8, 12, 8), A(t.Accent, 0.12), A(t.Accent, 0.32));
        _btDyn.ErrorPanel.Margin = new Thickness(0, 8, 0, 0);
        _btDyn.ErrorPanel.Visibility = Visibility.Collapsed;
        root.Children.Add(_btDyn.ErrorPanel);

        // ---- радиомодуль выключен или недоступен ----
        if (!cc.BluetoothAvailable || !cc.BluetoothOn)
        {
            var offSp = new StackPanel { Orientation = Orientation.Vertical };
            if (!cc.BluetoothAvailable)
            {
                offSp.Children.Add(Ui.Text("Bluetooth недоступен", 13.5, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont));
                var d0 = Ui.Text("Адаптер не найден или отключён в системе. Список устройств появится, когда адаптер станет доступен.", 11.5, t.SubBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 16);
                d0.Margin = new Thickness(0, 3, 0, 0);
                offSp.Children.Add(d0);
            }
            else
            {
                offSp.Children.Add(Ui.Text("Bluetooth выключен", 13.5, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont));
                var d = Ui.Text("Включите Bluetooth, чтобы увидеть сопряжённые устройства и переключиться на другое.", 11.5, t.SubBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 16);
                d.Margin = new Thickness(0, 3, 0, 0);
                offSp.Children.Add(d);
                var onBtn = ActionButton("Включить Bluetooth", true, () =>
                {
                    var c = _c.Control;
                    if (c.BluetoothAvailable && !c.BluetoothOn && !c.RadioBusy) _ = ToggleBtRadioAsync();
                });
                onBtn.HorizontalAlignment = HorizontalAlignment.Left;
                onBtn.Margin = new Thickness(0, 12, 0, 0);
                offSp.Children.Add(onBtn);
            }
            var offPanel = Panel(offSp, 16, new Thickness(14, 13, 14, 14));
            offPanel.Margin = new Thickness(0, 12, 0, 0);
            root.Children.Add(offPanel);
            _btBuilding = false;
            UpdateBtDynamic();
            return root;
        }

        // ---- параметры адаптера ----
        root.Children.Add(Spacer(14));
        root.Children.Add(SectionTitle("Параметры адаптера", "радиомодуль Bluetooth"));
        var pg = new Grid();
        pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < 3; i++) pg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var adCell = BuildWifiParamCell("Адаптер", out var adVal); _btDyn.AdapterValue = adVal;
        Grid.SetRow(adCell, 0); Grid.SetColumn(adCell, 0); pg.Children.Add(adCell);
        var addrCell = BuildWifiParamCell("Адрес адаптера", out var addrVal); _btDyn.AddressValue = addrVal;
        Grid.SetRow(addrCell, 0); Grid.SetColumn(addrCell, 1); pg.Children.Add(addrCell);
        var conCell = BuildWifiParamCell("Подключено", out var conVal); _btDyn.ConnectedValue = conVal;
        Grid.SetRow(conCell, 1); Grid.SetColumn(conCell, 0); pg.Children.Add(conCell);
        var pairCell = BuildWifiParamCell("Сопряжено", out var pairVal); _btDyn.PairedValue = pairVal;
        Grid.SetRow(pairCell, 1); Grid.SetColumn(pairCell, 1); pg.Children.Add(pairCell);
        var clsCell = BuildWifiParamCell("Классический Bluetooth", out var clsVal); _btDyn.ClassicValue = clsVal;
        Grid.SetRow(clsCell, 2); Grid.SetColumn(clsCell, 0); pg.Children.Add(clsCell);
        var leCell = BuildWifiParamCell("Bluetooth LE", out var leVal); _btDyn.LeValue = leVal;
        Grid.SetRow(leCell, 2); Grid.SetColumn(leCell, 1); pg.Children.Add(leCell);
        root.Children.Add(Panel(pg, 16, new Thickness(13, 3, 13, 4)));

        // ---- сопряжённые устройства ----
        root.Children.Add(Spacer(14));
        root.Children.Add(SectionTitle("Сопряжённые устройства", "…", tb => _btDyn.ListInfo = tb));

        var listPanel = new StackPanel { Orientation = Orientation.Vertical };
        foreach (var dev in bt.Devices)
        {
            var row = BuildBtRow(dev);
            _btRows.Add(row);
            _btRowsById[row.Id] = row;
            row.Box.Margin = new Thickness(0, 0, 0, 6);
            listPanel.Children.Add(row.Box);
        }
        root.Children.Add(listPanel);

        var emptyText = Ui.Text("Поиск сопряжённых устройств…", 12, t.SubBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 16);
        _btDyn.EmptyText = emptyText;
        var emptyPanel = Panel(emptyText, 14, new Thickness(13, 14, 13, 14));
        _btDyn.EmptyPanel = emptyPanel;
        if (bt.Devices.Count > 0) emptyPanel.Visibility = Visibility.Collapsed;
        root.Children.Add(emptyPanel);

        var foot = Ui.Text("Подключение и отключение аудиоустройств выполняются штатными профилями Windows (A2DP / Hands-Free). При подключении нового аудиоустройства предыдущее отключается автоматически. Телефон, ноутбук и BLE-устройства подключаются через параметры Windows.", 10, t.SubBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 14);
        foot.TextAlignment = TextAlignment.Center;
        foot.Margin = new Thickness(12, 8, 12, 2);
        root.Children.Add(foot);

        _btBuilding = false;
        UpdateBtDynamic();
        return root;
    }

    private BtRow BuildBtRow(BtDevice dev)
    {
        var t = T;
        var row = new BtRow { Id = dev.Id };
        var stack = new StackPanel { Orientation = Orientation.Vertical };
        string id = dev.Id;

        var head = new Grid { Background = Brushes.Transparent };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Head = head;

        // иконка типа устройства
        row.Icon = Icons.Make(BtKindIcon(dev), 17, t.TextBrush);
        row.IconBox = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(10), Background = t.TrackBrush,
            Child = row.Icon, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
        };
        head.Children.Add(row.IconBox);

        var textSp = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0), IsHitTestVisible = false };
        row.Name = Ui.Text(dev.Name, 13, t.TextBrush, FontWeights.SemiBold);
        row.Sub = Ui.Text("", 10.5, t.SubBrush, FontWeights.Medium);
        row.Sub.Margin = new Thickness(0, 1, 0, 0);
        row.Err = Ui.Text("", 10.5, t.AccentBrush, FontWeights.SemiBold, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 14);
        row.Err.Margin = new Thickness(0, 3, 0, 0);
        row.Err.Visibility = Visibility.Collapsed;
        textSp.Children.Add(row.Name);
        textSp.Children.Add(row.Sub);
        textSp.Children.Add(row.Err);
        Grid.SetColumn(textSp, 1);
        head.Children.Add(textSp);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        row.CheckIcon = Icons.Make(Icons.CheckCircle, 17, t.AccentBrush);
        row.CheckIcon.Margin = new Thickness(0, 0, 6, 0);
        row.CheckIcon.Visibility = Visibility.Collapsed;
        right.Children.Add(row.CheckIcon);

        row.ActionLabel = Ui.Text("Подключиться", 10.5, t.TextBrush, FontWeights.SemiBold);
        row.ActionChip = new Border
        {
            CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 5, 9, 5), Background = t.TrackBrush,
            BorderBrush = A(t.Text, 0.10), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center,
            Child = row.ActionLabel, Visibility = Visibility.Collapsed,
        };
        right.Children.Add(row.ActionChip);

        row.WindowsChip = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 4, 7, 4), Background = t.TrackBrush,
            VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
            Child = Ui.Text("через Windows", 9.5, t.SubBrush, FontWeights.SemiBold),
        };
        right.Children.Add(row.WindowsChip);
        Grid.SetColumn(right, 2);
        head.Children.Add(right);

        head.MouseEnter += (_, _) => { row.Hover = true; RefreshBtRow(row); };
        head.MouseLeave += (_, _) => { row.Hover = false; RefreshBtRow(row); };
        head.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (head.IsMouseOver) OnBtRowClick(id);
        };
        stack.Children.Add(head);

        row.Box = new Border
        {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(10, 9, 10, 9), Child = stack,
            BorderThickness = new Thickness(1), BorderBrush = t.BorderBrush, Background = t.InnerBrush,
            SnapsToDevicePixels = true,
        };
        ApplyBtRowDynamic(row, dev);
        return row;
    }

    private static void SetVisible(UIElement e, bool visible)
    {
        var v = visible ? Visibility.Visible : Visibility.Collapsed;
        if (e.Visibility != v) e.Visibility = v;
    }

    private void ApplyBtRowDynamic(BtRow row, BtDevice dev)
    {
        var t = T;
        var bt = _c.Bt;
        var cc = _c.Control;
        bool connected = dev.IsConnected;
        bool pendingThis = bt.Busy && bt.PendingDeviceId == dev.Id;
        bool pendingConnect = pendingThis && bt.PendingIsConnect;
        bool pendingDisconnect = pendingThis && !bt.PendingIsConnect;
        bool connectable = dev.IsAudio && cc.BluetoothAvailable && cc.BluetoothOn;
        string typeLabel = BtKindLabel(dev);
        string err = bt.Error.Length > 0 && bt.ErrorDeviceId == dev.Id ? bt.Error : "";
        bool clickable = connectable && !bt.Busy;
        bool hover = row.Hover && clickable;

        string sub;
        if (pendingConnect) sub = "Подключение…";
        else if (pendingDisconnect) sub = "Отключение…";
        else if (connected) sub = $"Подключено · {typeLabel}";
        else sub = $"{typeLabel} · не подключено";
        SetText(row.Sub, sub);
        SetText(row.Err, err);
        SetVisible(row.Err, err.Length > 0);

        // Стили и кисти пересобираем только при изменении состояния строки.
        string styleSig = $"{(connected ? 1 : 0)}{(pendingThis ? 1 : 0)}{(pendingConnect ? 1 : 0)}{(pendingDisconnect ? 1 : 0)}{(connectable ? 1 : 0)}{(bt.Busy ? 1 : 0)}{(dev.IsAudio ? 1 : 0)}{(clickable ? 1 : 0)}{(hover ? 1 : 0)}{(err.Length > 0 ? 1 : 0)}";
        if (styleSig == row.StyleSig) return;
        row.StyleSig = styleSig;

        SetFg(row.Sub, connected || pendingThis ? t.AccentBrush : t.SubBrush);
        SetFill(row.Icon, connected || pendingThis ? t.AccentBrush : t.TextBrush);
        SetBg(row.IconBox, connected || pendingThis ? A(t.Accent, 0.16) : t.TrackBrush);
        SetFg(row.Name, t.TextBrush);

        SetOpacity(row.Box, bt.Busy && !pendingThis ? 0.55 : (!connectable ? 0.82 : 1.0));
        SetBg(row.Box, connected ? (hover ? A(t.Accent, 0.16) : A(t.Accent, 0.11)) : hover ? t.TrackBrush : t.InnerBrush);
        SetBorder(row.Box, connected ? A(t.Accent, 0.42) : hover ? A(t.Accent, 0.35) : t.BorderBrush);
        var cur = clickable ? Cursors.Hand : Cursors.Arrow;
        if (!ReferenceEquals(row.Head.Cursor, cur)) row.Head.Cursor = cur;

        SetVisible(row.CheckIcon, connected);
        SetFill(row.CheckIcon, t.AccentBrush);

        if (dev.IsAudio)
        {
            SetVisible(row.ActionChip, true);
            SetVisible(row.WindowsChip, false);
            SetText(row.ActionLabel, pendingConnect ? "Подключение…" : pendingDisconnect ? "Отключение…" : connected ? "Отключиться" : "Подключиться");
            SetFg(row.ActionLabel, pendingThis ? t.AccentBrush : t.TextBrush);
            SetBg(row.ActionChip, t.TrackBrush);
            SetBorder(row.ActionChip, connected || pendingThis ? A(t.Accent, 0.38) : hover ? A(t.Accent, 0.35) : A(t.Text, 0.10));
        }
        else
        {
            SetVisible(row.ActionChip, false);
            SetVisible(row.WindowsChip, true);
        }
    }

    private void RefreshBtRow(BtRow row)
    {
        var dev = _c.Bt.Devices.FirstOrDefault(d => d.Id == row.Id);
        if (dev != null) ApplyBtRowDynamic(row, dev);
    }

    private static string BtKindLabel(BtDevice d)
    {
        if (d.IsBleOnly) return "BLE-устройство";
        return d.Kind switch
        {
            BtDeviceKind.Headphones => "Наушники",
            BtDeviceKind.Phone => "Телефон",
            BtDeviceKind.Laptop => "Ноутбук",
            _ => "Устройство",
        };
    }

    private static string BtKindIcon(BtDevice d)
    {
        if (d.IsBleOnly) return Icons.Devices;
        return d.Kind switch
        {
            BtDeviceKind.Headphones => Icons.Headset,
            BtDeviceKind.Phone => Icons.Phone,
            BtDeviceKind.Laptop => Icons.Laptop,
            _ => Icons.Devices,
        };
    }

    private static string BtDevicesWord(int n)
    {
        int m100 = n % 100, m10 = n % 10;
        if (m100 >= 11 && m100 <= 14) return "устройств";
        if (m10 == 1) return "устройство";
        if (m10 >= 2 && m10 <= 4) return "устройства";
        return "устройств";
    }

    private string ComputeBtSig(bool avail, bool on)
    {
        var bt = _c.Bt;
        var sb = new StringBuilder(256);
        sb.Append(on ? '1' : '0').Append(avail ? '1' : '0').Append('|');
        foreach (var d in bt.Devices)
        {
            sb.Append(d.Id).Append('\u0001')
              .Append(d.Name).Append('\u0001')
              .Append(d.IsBleOnly ? '1' : '0').Append((int)d.Kind)
              .Append(d.IsAudio ? '1' : '0')
              .Append(d.IsConnected ? '1' : '0')
              .Append('\u0002');
        }
        return sb.ToString();
    }

    // ---------------- действия ----------------

    private async Task ToggleBtRadioAsync()
    {
        try { await _c.Control.ToggleBluetoothAsync(); }
        catch (Exception ex) { Log.Error("Bluetooth: переключатель радиомодуля", ex); }
    }

    private void OnBtRowClick(string id)
    {
        var bt = _c.Bt;
        var cc = _c.Control;
        if (!cc.BluetoothAvailable || !cc.BluetoothOn || bt.Busy) return;
        var dev = bt.Devices.FirstOrDefault(d => d.Id == id);
        if (dev == null || !dev.IsAudio) return;
        if (dev.IsConnected) _ = bt.DisconnectAsync(dev);
        else _ = bt.ConnectAsync(dev);
        UpdateBtDynamic();
    }

    // ---------------- динамика ----------------

    public void OnBtUpdated()
    {
        if (!_expanded || _alertViewItem != null || _tab != (int)TabId.Control || !_ctrlBtOpen) return;
        UpdateBtDynamic();
    }

    private void UpdateBtDynamic()
    {
        if (!_ctrlBtOpen || _alertViewItem != null || !_expanded || _tab != (int)TabId.Control) return;
        try
        {
            var t = T;
            var cc = _c.Control;
            var bt = _c.Bt;
            bool avail = cc.BluetoothAvailable;
            bool on = cc.BluetoothOn;

            string sig = ComputeBtSig(avail, on);
            if (!_btBuilding && sig != _btListSig)
            {
                RebuildBtPreservingScroll();
                return;
            }

            // ---- сводка ----
            var connectedDevs = bt.Devices.Where(d => d.IsConnected).ToList();
            string title, sub;
            bool accentIcon;
            if (!avail)
            {
                title = cc.RadioReady ? "Bluetooth недоступен" : "Определение адаптера…";
                sub = cc.RadioReady ? "Адаптер не найден или отключён в системе." : "Проверяем Bluetooth-адаптер.";
                accentIcon = false;
            }
            else if (!on)
            {
                title = "Bluetooth выключен";
                sub = "Включите Bluetooth, чтобы увидеть сопряжённые устройства.";
                accentIcon = false;
            }
            else if (bt.Busy && bt.PendingName.Length > 0)
            {
                if (bt.PendingIsConnect)
                {
                    title = $"Подключение к «{bt.PendingName}»…";
                    var cur = connectedDevs.FirstOrDefault();
                    sub = cur != null ? $"сейчас подключено: {cur.Name}" : "ожидание ответа устройства…";
                }
                else
                {
                    title = $"Отключение «{bt.PendingName}»…";
                    sub = "ожидание ответа устройства…";
                }
                accentIcon = true;
            }
            else if (connectedDevs.Count == 1)
            {
                title = connectedDevs[0].Name;
                sub = $"Подключено · {BtKindLabel(connectedDevs[0])} · {connectedDevs.Count} из {bt.Devices.Count}";
                accentIcon = true;
            }
            else if (connectedDevs.Count > 1)
            {
                title = $"Подключено устройств: {connectedDevs.Count}";
                sub = string.Join(" · ", connectedDevs.Take(3).Select(d => d.Name)) + (connectedDevs.Count > 3 ? "…" : "");
                accentIcon = true;
            }
            else
            {
                title = "Нет подключённых устройств";
                sub = bt.Devices.Count == 0
                    ? (bt.HasQueried ? "Сопряжённые устройства не найдены." : "Поиск сопряжённых устройств…")
                    : "Нажмите на аудиоустройство в списке ниже, чтобы подключиться.";
                accentIcon = false;
            }
            SetText(_btDyn.StatusTitle, title);
            SetText(_btDyn.StatusSub, sub);
            SetBg(_btDyn.SummaryIconBox, accentIcon ? A(t.Accent, 0.16) : t.TrackBrush);
            SetFill(_btDyn.SummaryIcon, accentIcon ? t.AccentBrush : t.SubBrush);

            // ---- переключатель радиомодуля ----
            if (_btDyn.RadioToggle != null)
            {
                var sw = _btDyn.RadioToggle;
                if (!cc.RadioBusy && sw.IsChecked != on) sw.SetInitial(on);
                bool can = avail && !cc.RadioBusy;
                SetOpacity(sw, avail ? 1.0 : 0.4);
                if (sw.IsHitTestVisible != can) sw.IsHitTestVisible = can;
                var cur = can ? Cursors.Hand : Cursors.Arrow;
                if (!ReferenceEquals(sw.Cursor, cur)) sw.Cursor = cur;
            }
            // ---- кнопка «Обновить» ----
            if (_btDyn.RefreshBtn != null)
            {
                bool can = avail && on;
                SetOpacity(_btDyn.RefreshBtn, can ? 1.0 : 0.45);
                if (_btDyn.RefreshBtn.IsHitTestVisible != can) _btDyn.RefreshBtn.IsHitTestVisible = can;
                var cur = can ? Cursors.Hand : Cursors.Arrow;
                if (!ReferenceEquals(_btDyn.RefreshBtn.Cursor, cur)) _btDyn.RefreshBtn.Cursor = cur;
            }
            // ---- общий баннер ошибки ----
            if (_btDyn.ErrorPanel != null && _btDyn.ErrorBanner != null)
            {
                string err = bt.Error;
                bool rowHas = err.Length > 0 && bt.ErrorDeviceId.Length > 0 && _btRowsById.ContainsKey(bt.ErrorDeviceId);
                bool show = err.Length > 0 && !rowHas;
                SetText(_btDyn.ErrorBanner, show ? err : "");
                var vis = show ? Visibility.Visible : Visibility.Collapsed;
                if (_btDyn.ErrorPanel.Visibility != vis) _btDyn.ErrorPanel.Visibility = vis;
            }

            if (!avail || !on) return; // список и параметры в выключенном состоянии не построены

            // ---- параметры ----
            bool hasData = bt.HasQueried && bt.LastQueryOk;
            int connectedCount = connectedDevs.Count;
            SetText(_btDyn.AdapterValue, bt.AdapterName.Length > 0 ? bt.AdapterName : "—");
            SetText(_btDyn.AddressValue, bt.AdapterAddress.Length > 0 ? bt.AdapterAddress : "—");
            SetText(_btDyn.ConnectedValue, hasData ? $"{connectedCount} из {bt.Devices.Count}" : "—");
            SetText(_btDyn.PairedValue, hasData ? $"{bt.Devices.Count} {BtDevicesWord(bt.Devices.Count)}" : "—");
            SetText(_btDyn.ClassicValue, hasData ? (bt.ClassicSupported ? "поддерживается" : "нет") : "—");
            SetText(_btDyn.LeValue, hasData ? (bt.LeSupported ? "поддерживается" : "нет") : "—");

            // ---- список ----
            if (_btDyn.ListInfo != null)
            {
                int n = bt.Devices.Count;
                SetText(_btDyn.ListInfo, bt.Busy && bt.PendingName.Length > 0
                    ? (bt.PendingIsConnect ? "подключение…" : "отключение…")
                    : n == 0 ? (bt.HasQueried ? "нет устройств" : "поиск устройств…") : $"{n} {BtDevicesWord(n)} · нажмите на аудиоустройство");
            }
            if (_btDyn.EmptyPanel != null && _btDyn.EmptyText != null)
            {
                bool empty = bt.Devices.Count == 0;
                var vis = empty ? Visibility.Visible : Visibility.Collapsed;
                if (_btDyn.EmptyPanel.Visibility != vis) _btDyn.EmptyPanel.Visibility = vis;
                if (empty)
                {
                    if (!bt.HasQueried || (bt.LastQueryOk && bt.LastError.Length == 0))
                        SetText(_btDyn.EmptyText, "Поиск сопряжённых устройств…");
                    else if (!bt.LastQueryOk)
                        SetText(_btDyn.EmptyText, "Не удалось получить список устройств. Нажмите «Обновить».");
                    else
                        SetText(_btDyn.EmptyText, "Сопряжённых устройств нет. Добавьте устройство через параметры Windows.");
                }
            }
            foreach (var row in _btRows)
            {
                var dev = bt.Devices.FirstOrDefault(x => x.Id == row.Id);
                if (dev != null) ApplyBtRowDynamic(row, dev);
            }
        }
        catch (Exception ex) { Log.Error("Bluetooth: интерфейс", ex); }
    }
}
