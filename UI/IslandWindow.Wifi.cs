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
    private bool _ctrlWifiOpen;
    private string _wifiFormSsid = "";
    private string _wifiPasswordDraft = "";
    private string _wifiFormError = "";
    private string _wifiLocalError = "";
    private string _wifiLocalErrorSsid = "";
    private string _wifiAttemptSsid = "";
    private string _wifiListSig = "";
    private bool _wifiListDirty;
    private bool _wifiBuilding;
    private PasswordBox? _wifiPassBox;
    private TextBlock? _wifiPassPlaceholder;
    private WifiDyn _wifiDyn = new();
    private readonly List<WifiRow> _wifiRows = new();
    private readonly Dictionary<string, WifiRow> _wifiRowsBySsid = new(StringComparer.Ordinal);

    private sealed class WifiDyn
    {
        public TextBlock? StatusTitle, StatusSub, ErrorBanner, EmptyText, ListInfo;
        public Border? ErrorPanel, EmptyPanel, SummaryIconBox, RefreshBtn;
        public ToggleSwitch? RadioToggle;
        public Path? SummaryIcon;
        public TextBlock? SecValue, SignalValue, Ipv4Value, GwValue, MacValue, AdapterValue, FormErrorText;
    }

    private sealed class WifiRow
    {
        public string Ssid = "";
        public Border Box = null!;
        public Grid Head = null!;
        public Rectangle[] Bars = Array.Empty<Rectangle>();
        public TextBlock Name = null!, Sub = null!, Err = null!;
        public Path CheckIcon = null!, LockIcon = null!;
        public Border SavedChip = null!, LockBox = null!;
        public bool Hover;
        public string StyleSig = "";
    }

    // ================= WI-FI: СЕТИ И ПАРАМЕТРЫ ПОДКЛЮЧЕНИЯ =================

    private void OpenWifiView()
    {
        ResetBtView();
        ResetAudioView();
        _ctrlVendorOpen = false;
        _ctrlWifiOpen = true;
        _wifiFormSsid = "";
        _wifiFormError = "";
        _wifiPasswordDraft = "";
        _wifiLocalError = "";
        _wifiLocalErrorSsid = "";
        _wifiListDirty = false;
        RefreshCardBody(force: true);
        MeasureCardNow();
        try { _bodyScroll.ScrollToTop(); } catch { }
        // Подписываемся на обновления списка только пока открыт этот экран.
        _c.Wifi.SetActive(true, _c.Control.WifiOn);
        _c.Wifi.RequestScan();
    }

    private void CloseWifiView()
    {
        _ctrlWifiOpen = false;
        _wifiFormSsid = "";
        _wifiFormError = "";
        _wifiPasswordDraft = "";
        _wifiLocalError = "";
        _wifiLocalErrorSsid = "";
        _wifiListDirty = false;
        _c.Wifi.SetActive(false, _c.Control.WifiOn);
        RefreshCardBody(force: true);
        MeasureCardNow();
        try { _bodyScroll.ScrollToTop(); } catch { }
    }

    /// <summary>Сброс состояния экрана Wi‑Fi при уходе с вкладки «Центр управления» или сворачивании карточки.</summary>
    private void ResetWifiView()
    {
        if (!_ctrlWifiOpen && _wifiFormSsid.Length == 0 && _wifiAttemptSsid.Length == 0) return;
        _ctrlWifiOpen = false;
        _wifiFormSsid = "";
        _wifiFormError = "";
        _wifiPasswordDraft = "";
        _wifiLocalError = "";
        _wifiLocalErrorSsid = "";
        _wifiAttemptSsid = "";
        _wifiListDirty = false;
        try { _c.Wifi.SetActive(false, _c.Control.WifiOn); } catch { }
    }

    private void RebuildWifiPreservingScroll()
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

    private FrameworkElement BuildWifiView()
    {
        var t = T;
        var cc = _c.Control;
        var wifi = _c.Wifi;
        _wifiBuilding = true;
        _wifiRows.Clear();
        _wifiRowsBySsid.Clear();
        _wifiPassBox = null;
        _wifiPassPlaceholder = null;
        _wifiDyn = new WifiDyn();
        _wifiListSig = ComputeWifiSig(cc.WifiAvailable, cc.WifiOn);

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
        var back = Ui.Pressable(backSp, CloseWifiView, t.InnerBrush, t.TrackBrush, 11, new Thickness(6, 8, 12, 8), t.BorderBrush, 1);
        back.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(back);

        var titleSp = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
        titleSp.Children.Add(Ui.Text("Wi‑Fi", 14.5, t.TextBrush, FontWeights.Bold, Ui.DisplayFont));
        titleSp.Children.Add(Ui.Text("сети и параметры подключения", 10.5, t.SubBrush, FontWeights.Medium));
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
            if (c.WifiAvailable && c.WifiOn) _c.Wifi.RequestScan();
        }, t.InnerBrush, t.TrackBrush, 11, new Thickness(9, 8, 11, 8), t.BorderBrush, 1);
        refBtn.VerticalAlignment = VerticalAlignment.Center;
        _wifiDyn.RefreshBtn = refBtn;
        Grid.SetColumn(refBtn, 2);
        top.Children.Add(refBtn);
        root.Children.Add(top);

        // ---- сводка: текущая сеть + переключатель радиомодуля ----
        root.Children.Add(Spacer(12));
        var summary = new Grid();
        summary.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        summary.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var sumIcon = Icons.Make(Icons.Wifi, 21, t.SubBrush);
        _wifiDyn.SummaryIcon = sumIcon;
        _wifiDyn.SummaryIconBox = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(13), Background = t.TrackBrush,
            Child = sumIcon, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 11, 0),
            IsHitTestVisible = false,
        };
        summary.Children.Add(_wifiDyn.SummaryIconBox);

        var sSp = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        _wifiDyn.StatusTitle = Ui.Text("…", 15, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        _wifiDyn.StatusSub = Ui.Text("…", 11, t.SubBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 15);
        _wifiDyn.StatusSub.Margin = new Thickness(0, 2, 0, 0);
        sSp.Children.Add(_wifiDyn.StatusTitle);
        sSp.Children.Add(_wifiDyn.StatusSub);
        Grid.SetColumn(sSp, 1);
        summary.Children.Add(sSp);

        if (cc.WifiAvailable)
        {
            var sw = new ToggleSwitch();
            sw.SetBrushes(t.TrackBrush, t.AccentBrush, t.Brush(ThemeRuntime.Mix(t.Text, t.Subtext, 0.5)), t.OnAccentBrush);
            sw.SetInitial(cc.WifiOn);
            sw.VerticalAlignment = VerticalAlignment.Center;
            sw.Toggled += v =>
            {
                var c = _c.Control;
                if (c.RadioBusy) { if (sw.IsChecked != c.WifiOn) sw.SetInitial(c.WifiOn); return; }
                if (v != c.WifiOn) _ = ToggleWifiRadioAsync();
            };
            _wifiDyn.RadioToggle = sw;
            Grid.SetColumn(sw, 2);
            summary.Children.Add(sw);
        }
        root.Children.Add(Panel(summary, 16, new Thickness(12, 11, 12, 11)));

        // ---- общая ошибка (для случая, когда сеть не найдена в списке) ----
        _wifiDyn.ErrorBanner = Ui.Text("", 11, t.AccentBrush, FontWeights.SemiBold, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 15);
        _wifiDyn.ErrorPanel = Panel(_wifiDyn.ErrorBanner, 12, new Thickness(12, 8, 12, 8), A(t.Accent, 0.12), A(t.Accent, 0.32));
        _wifiDyn.ErrorPanel.Margin = new Thickness(0, 8, 0, 0);
        _wifiDyn.ErrorPanel.Visibility = Visibility.Collapsed;
        root.Children.Add(_wifiDyn.ErrorPanel);

        // ---- радиомодуль выключен или недоступен ----
        if (!cc.WifiAvailable || !cc.WifiOn)
        {
            var offSp = new StackPanel { Orientation = Orientation.Vertical };
            if (!cc.WifiAvailable)
            {
                offSp.Children.Add(Ui.Text("Wi‑Fi недоступен", 13.5, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont));
                var d0 = Ui.Text("Беспроводной адаптер не найден или отключён в системе. Список сетей появится, когда адаптер станет доступен.", 11.5, t.SubBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 16);
                d0.Margin = new Thickness(0, 3, 0, 0);
                offSp.Children.Add(d0);
            }
            else
            {
                offSp.Children.Add(Ui.Text("Wi‑Fi выключен", 13.5, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont));
                var d = Ui.Text("Включите Wi‑Fi, чтобы увидеть доступные сети и переключиться на другую.", 11.5, t.SubBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 16);
                d.Margin = new Thickness(0, 3, 0, 0);
                offSp.Children.Add(d);
                var onBtn = ActionButton("Включить Wi‑Fi", true, () =>
                {
                    var c = _c.Control;
                    if (c.WifiAvailable && !c.WifiOn && !c.RadioBusy) _ = ToggleWifiRadioAsync();
                });
                onBtn.HorizontalAlignment = HorizontalAlignment.Left;
                onBtn.Margin = new Thickness(0, 12, 0, 0);
                offSp.Children.Add(onBtn);
            }
            var offPanel = Panel(offSp, 16, new Thickness(14, 13, 14, 14));
            offPanel.Margin = new Thickness(0, 12, 0, 0);
            root.Children.Add(offPanel);
            _wifiBuilding = false;
            UpdateWifiDynamic();
            return root;
        }

        // ---- параметры текущего подключения ----
        root.Children.Add(Spacer(14));
        root.Children.Add(SectionTitle("Параметры подключения", "текущая сеть"));
        var pg = new Grid();
        pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < 3; i++) pg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var ipCell = BuildWifiParamCell("IPv4-адрес", out var ipVal); _wifiDyn.Ipv4Value = ipVal;
        Grid.SetRow(ipCell, 0); Grid.SetColumn(ipCell, 0); pg.Children.Add(ipCell);
        var gwCell = BuildWifiParamCell("Шлюз", out var gwVal); _wifiDyn.GwValue = gwVal;
        Grid.SetRow(gwCell, 0); Grid.SetColumn(gwCell, 1); pg.Children.Add(gwCell);
        var sigCell = BuildWifiParamCell("Сигнал", out var sigVal); _wifiDyn.SignalValue = sigVal;
        Grid.SetRow(sigCell, 1); Grid.SetColumn(sigCell, 0); pg.Children.Add(sigCell);
        var secCell = BuildWifiParamCell("Безопасность", out var secVal); _wifiDyn.SecValue = secVal;
        Grid.SetRow(secCell, 1); Grid.SetColumn(secCell, 1); pg.Children.Add(secCell);
        var macCell = BuildWifiParamCell("MAC-адрес", out var macVal); _wifiDyn.MacValue = macVal;
        Grid.SetRow(macCell, 2); Grid.SetColumn(macCell, 0); pg.Children.Add(macCell);
        var adCell = BuildWifiParamCell("Адаптер", out var adVal); _wifiDyn.AdapterValue = adVal;
        Grid.SetRow(adCell, 2); Grid.SetColumn(adCell, 1); pg.Children.Add(adCell);
        root.Children.Add(Panel(pg, 16, new Thickness(13, 3, 13, 4)));

        // ---- доступные сети ----
        root.Children.Add(Spacer(14));
        root.Children.Add(SectionTitle("Доступные сети", "…", tb => _wifiDyn.ListInfo = tb));

        var listPanel = new StackPanel { Orientation = Orientation.Vertical };
        foreach (var net in wifi.Networks)
        {
            var row = BuildWifiRow(net);
            _wifiRows.Add(row);
            _wifiRowsBySsid[row.Ssid] = row;
            row.Box.Margin = new Thickness(0, 0, 0, 6);
            listPanel.Children.Add(row.Box);
        }
        root.Children.Add(listPanel);

        var emptyText = Ui.Text("Поиск доступных сетей…", 12, t.SubBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 16);
        _wifiDyn.EmptyText = emptyText;
        var emptyPanel = Panel(emptyText, 14, new Thickness(13, 14, 13, 14));
        _wifiDyn.EmptyPanel = emptyPanel;
        if (wifi.Networks.Count > 0) emptyPanel.Visibility = Visibility.Collapsed;
        root.Children.Add(emptyPanel);

        var foot = Ui.Text("Пароль новой сети сохраняется в профиле Windows. Переключение сетей выполняется штатными средствами WLAN.", 10, t.SubBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None);
        foot.TextAlignment = TextAlignment.Center;
        foot.Margin = new Thickness(12, 8, 12, 2);
        root.Children.Add(foot);

        _wifiBuilding = false;
        UpdateWifiDynamic();
        return root;
    }

    private FrameworkElement BuildWifiParamCell(string label, out TextBlock value)
    {
        var t = T;
        var sp = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 7, 8, 6) };
        sp.Children.Add(Ui.Text(label.ToUpperInvariant(), 9, t.SubBrush, FontWeights.SemiBold, Ui.TextFont, 0.85));
        value = Ui.Text("—", 11.5, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        value.Margin = new Thickness(0, 2, 0, 0);
        sp.Children.Add(value);
        return sp;
    }

    private WifiRow BuildWifiRow(WifiNetwork net)
    {
        var t = T;
        var row = new WifiRow { Ssid = net.Ssid };
        var stack = new StackPanel { Orientation = Orientation.Vertical };

        var head = new Grid { Background = Brushes.Transparent };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Head = head;

        // иконка: 4 полоски уровня сигнала
        var barSp = new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 7),
        };
        double[] hs = { 4, 7, 10, 13 };
        row.Bars = new Rectangle[4];
        for (int i = 0; i < 4; i++)
        {
            var r = new Rectangle { Width = 3.5, Height = hs[i], RadiusX = 1.5, RadiusY = 1.5, Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0) };
            row.Bars[i] = r;
            barSp.Children.Add(r);
        }
        var iconBox = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(10), Background = t.TrackBrush,
            Child = barSp, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
        };
        head.Children.Add(iconBox);

        var textSp = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0), IsHitTestVisible = false };
        row.Name = Ui.Text(net.Ssid, 13, t.TextBrush, FontWeights.SemiBold);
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

        var right = new Grid { VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        row.CheckIcon = Icons.Make(Icons.CheckCircle, 18, t.AccentBrush);
        row.CheckIcon.Visibility = Visibility.Collapsed;
        row.LockIcon = Icons.Make(Icons.Lock, 13, t.SubBrush);
        row.LockBox = new Border { Width = 24, Height = 24, Child = row.LockIcon, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        row.SavedChip = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 4, 7, 4), Background = t.TrackBrush,
            Child = Ui.Text("Сохранена", 9.5, t.SubBrush, FontWeights.SemiBold),
            VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
        };
        right.Children.Add(row.CheckIcon);
        right.Children.Add(row.LockBox);
        right.Children.Add(row.SavedChip);
        Grid.SetColumn(right, 2);
        head.Children.Add(right);

        string ssid = net.Ssid;
        head.MouseEnter += (_, _) => { row.Hover = true; RefreshWifiRow(row); };
        head.MouseLeave += (_, _) => { row.Hover = false; RefreshWifiRow(row); };
        head.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (head.IsMouseOver) OnWifiRowClick(ssid);
        };
        stack.Children.Add(head);

        if (_wifiFormSsid == net.Ssid) stack.Children.Add(BuildWifiPasswordForm(net));

        row.Box = new Border
        {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(10, 9, 10, 9), Child = stack,
            BorderThickness = new Thickness(1), BorderBrush = t.BorderBrush, Background = t.InnerBrush,
            SnapsToDevicePixels = true,
        };
        ApplyWifiRowDynamic(row, net);
        return row;
    }

    private FrameworkElement BuildWifiPasswordForm(WifiNetwork net)
    {
        var t = T;
        var form = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 10, 0, 2) };

        var hint = Ui.Text($"Введите пароль сети «{net.Ssid}»", 11, t.TextBrush, FontWeights.SemiBold, wrap: TextWrapping.Wrap, trimming: TextTrimming.None);
        hint.Margin = new Thickness(0, 0, 0, 6);
        form.Children.Add(hint);

        var boxGrid = new Grid();
        var pb = new PasswordBox
        {
            Background = Brushes.Transparent,
            Foreground = t.TextBrush,
            CaretBrush = t.AccentBrush,
            SelectionBrush = t.AccentBrush,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 6, 8, 6),
            FontSize = 13,
            FontFamily = Ui.TextFont,
            FocusVisualStyle = null,
            PasswordChar = '●',
            MinHeight = 34,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        if (_wifiPasswordDraft.Length > 0) pb.Password = _wifiPasswordDraft;
        var placeholder = Ui.Text("Пароль", 13, t.SubBrush, FontWeights.Medium, opacity: 0.75);
        placeholder.HorizontalAlignment = HorizontalAlignment.Left;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.Margin = new Thickness(10, 0, 0, 0);
        placeholder.IsHitTestVisible = false;
        placeholder.Visibility = _wifiPasswordDraft.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        pb.PasswordChanged += (_, _) =>
        {
            _wifiPasswordDraft = pb.Password ?? "";
            placeholder.Visibility = _wifiPasswordDraft.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        };
        pb.PreviewMouseLeftButtonDown += (_, _) => BeginTyping();
        pb.GotKeyboardFocus += (_, _) => BeginTyping();
        pb.LostKeyboardFocus += (_, _) =>
        {
            EndTyping();
            if (_wifiListDirty)
            {
                _wifiListDirty = false;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try { RebuildWifiPreservingScroll(); } catch (Exception ex) { Log.Error("Wi‑Fi: обновление списка", ex); }
                }), DispatcherPriority.Background);
            }
        };
        pb.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; SubmitWifiPassword(); }
        };
        boxGrid.Children.Add(pb);
        boxGrid.Children.Add(placeholder);
        form.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(11), Background = t.TrackBrush, BorderBrush = t.BorderBrush,
            BorderThickness = new Thickness(1), Child = boxGrid,
        });
        _wifiPassBox = pb;
        _wifiPassPlaceholder = placeholder;

        var err = Ui.Text("", 11, t.AccentBrush, FontWeights.SemiBold, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 15);
        err.Margin = new Thickness(0, 6, 0, 0);
        err.Visibility = Visibility.Collapsed;
        _wifiDyn.FormErrorText = err;
        form.Children.Add(err);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var cancel = ActionButton("Отмена", false, CancelWifiForm);
        var ok = ActionButton("Подключиться", true, SubmitWifiPassword);
        ok.Margin = new Thickness(8, 0, 0, 0);
        btnRow.Children.Add(cancel);
        btnRow.Children.Add(ok);
        form.Children.Add(btnRow);
        return form;
    }

    private void ApplyWifiRowDynamic(WifiRow row, WifiNetwork net)
    {
        var t = T;
        var wifi = _c.Wifi;
        bool connected = wifi.Connected && wifi.CurrentSsid == net.Ssid;
        bool connecting = wifi.Busy && (wifi.ConnectingSsid == net.Ssid || (wifi.ConnectingSsid.Length == 0 && _wifiAttemptSsid == net.Ssid && wifi.Busy));
        bool saved = net.HasProfile && !string.IsNullOrEmpty(net.ProfileName);
        int q = connected ? wifi.CurrentQuality : net.Quality;

        string err = "";
        if (wifi.Error.Length > 0 && wifi.ErrorSsid == net.Ssid) err = wifi.Error;
        else if (_wifiLocalError.Length > 0 && _wifiLocalErrorSsid == net.Ssid) err = _wifiLocalError;

        bool clickable = net.Connectable && !wifi.Busy && !connected;
        bool hover = row.Hover && clickable;

        // Стили и кисти пересобираем только при изменении состояния строки (без A(...) и смены свойств на каждом тике).
        string styleSig = $"{(connected ? 1 : 0)}{(connecting ? 1 : 0)}{(saved ? 1 : 0)}{(err.Length > 0 ? 1 : 0)}|{q}|{(net.Secured ? 1 : 0)}{(net.IsOwe ? 1 : 0)}|{(net.Connectable ? 1 : 0)}{(wifi.Busy ? 1 : 0)}|{(clickable ? 1 : 0)}{(hover ? 1 : 0)}{(row.Hover ? 1 : 0)}";
        if (styleSig != row.StyleSig)
        {
            row.StyleSig = styleSig;
            SetWifiBars(row.Bars, q, connected ? t.AccentBrush : t.TextBrush, A(t.Text, 0.16));
            SetFg(row.Sub, connected || connecting ? t.AccentBrush : t.SubBrush);

            var checkVis = connected ? Visibility.Visible : Visibility.Collapsed;
            if (row.CheckIcon.Visibility != checkVis) row.CheckIcon.Visibility = checkVis;
            var savedVis = saved && !connected && !connecting ? Visibility.Visible : Visibility.Collapsed;
            if (row.SavedChip.Visibility != savedVis) row.SavedChip.Visibility = savedVis;
            var lockVis = net.Secured && !net.IsOwe && !saved && !connected && !connecting ? Visibility.Visible : Visibility.Collapsed;
            if (row.LockBox.Visibility != lockVis) row.LockBox.Visibility = lockVis;

            SetOpacity(row.Box, net.Connectable && !wifi.Busy ? 1.0 : 0.55);
            SetBg(row.Box, connected ? A(t.Accent, 0.11) : hover ? t.TrackBrush : t.InnerBrush);
            SetBorder(row.Box, connected ? A(t.Accent, 0.42) : hover ? A(t.Accent, 0.35) : t.BorderBrush);
            var cur = clickable ? Cursors.Hand : Cursors.Arrow;
            if (!ReferenceEquals(row.Head.Cursor, cur)) row.Head.Cursor = cur;
            if (!row.Hover && !ReferenceEquals(row.Box.RenderTransform, Transform.Identity)) row.Box.RenderTransform = Transform.Identity;
        }

        string sub;
        if (connected) sub = $"Подключено · {WifiSecurityLabel(net)} · {q}%";
        else if (connecting) sub = "Подключение…";
        else if (saved) sub = $"Сохранена · {WifiSecurityLabel(net)} · {q}%";
        else sub = $"{WifiSecurityLabel(net)} · {q}%" + (net.Secured && !net.IsOwe ? "" : " · без пароля");
        SetText(row.Sub, sub);

        SetText(row.Err, err);
        var errVis = err.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (row.Err.Visibility != errVis) row.Err.Visibility = errVis;
    }

    private void RefreshWifiRow(WifiRow row)
    {
        var net = _c.Wifi.Networks.FirstOrDefault(n => n.Ssid == row.Ssid);
        if (net != null) ApplyWifiRowDynamic(row, net);
    }

    private static void SetWifiBars(Rectangle[] bars, int quality, Brush on, Brush off)
    {
        int filled = quality >= 75 ? 4 : quality >= 50 ? 3 : quality >= 25 ? 2 : quality > 0 ? 1 : 0;
        for (int i = 0; i < bars.Length; i++)
        {
            var b = i < filled ? on : off;
            if (!ReferenceEquals(bars[i].Fill, b)) bars[i].Fill = b;
        }
    }

    private static string WifiSecurityLabel(WifiNetwork? n)
    {
        if (n == null) return "—";
        if (!n.Secured) return "Открытая";
        if (n.IsOwe) return "OWE";
        if (n.IsWpa3) return "WPA3-Personal";
        if (n.AuthAlgorithm == 4) return "WPA-Personal";
        if (n.AuthAlgorithm == 7 || n.AuthAlgorithm == 6) return "WPA2-Personal";
        return "Защищённая";
    }

    private static string WifiNetsWord(int n)
    {
        int m100 = n % 100, m10 = n % 10;
        if (m100 >= 11 && m100 <= 14) return "сетей";
        if (m10 == 1) return "сеть";
        if (m10 >= 2 && m10 <= 4) return "сети";
        return "сетей";
    }

    private string ComputeWifiSig(bool avail, bool on)
    {
        var wifi = _c.Wifi;
        var sb = new StringBuilder(256);
        sb.Append(on ? '1' : '0').Append(avail ? '1' : '0').Append('|').Append(_wifiFormSsid).Append('|');
        sb.Append(wifi.Connected ? wifi.CurrentSsid : "").Append('|');
        foreach (var n in wifi.Networks)
        {
            sb.Append(n.Ssid).Append('\u0001')
              .Append(n.HasProfile ? '1' : '0')
              .Append(n.Secured ? '1' : '0')
              .Append(n.Connectable ? '1' : '0')
              .Append(n.Connected ? '1' : '0')
              .Append('\u0002');
        }
        return sb.ToString();
    }

    // ---------------- действия ----------------

    private async Task ToggleWifiRadioAsync()
    {
        try { await _c.Control.ToggleWifiAsync(); }
        catch (Exception ex) { Log.Error("Wi‑Fi: переключатель радиомодуля", ex); }
    }

    private void OnWifiRowClick(string ssid)
    {
        var wifi = _c.Wifi;
        var cc = _c.Control;
        if (!cc.WifiAvailable || !cc.WifiOn || wifi.Busy) return;
        var net = wifi.Networks.FirstOrDefault(n => n.Ssid == ssid);
        if (net == null) return;
        if (wifi.Connected && wifi.CurrentSsid == net.Ssid) return;
        if (!net.Connectable)
        {
            _wifiLocalErrorSsid = ssid;
            _wifiLocalError = "Сеть сейчас недоступна для подключения.";
            UpdateWifiDynamic();
            return;
        }
        _wifiLocalError = "";
        _wifiLocalErrorSsid = "";

        if (net.Secured && !net.IsOwe && !net.HasProfile)
        {
            if (net.IsEnterprise)
            {
                _wifiLocalErrorSsid = ssid;
                _wifiLocalError = "Корпоративная сеть: подключите её через параметры Windows или профиль организации.";
                UpdateWifiDynamic();
                return;
            }
            if (_wifiFormSsid != ssid)
            {
                _wifiFormSsid = ssid;
                _wifiPasswordDraft = "";
                _wifiFormError = "";
                RebuildWifiPreservingScroll();
                FocusWifiPasswordBox();
            }
            else FocusWifiPasswordBox();
            return;
        }

        // сохранённый профиль или открытая сеть — подключаемся сразу
        _wifiFormSsid = "";
        _wifiFormError = "";
        _wifiAttemptSsid = ssid;
        _ = wifi.ConnectAsync(net);
        UpdateWifiDynamic();
    }

    private void FocusWifiPasswordBox()
    {
        try
        {
            BeginTyping();
            _wifiPassBox?.Focus();
        }
        catch { }
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                if (_wifiPassBox != null && !_wifiPassBox.IsKeyboardFocusWithin)
                {
                    BeginTyping();
                    _wifiPassBox.Focus();
                }
            }
            catch { }
        }), DispatcherPriority.Input);
    }

    private void CancelWifiForm()
    {
        _wifiFormSsid = "";
        _wifiPasswordDraft = "";
        _wifiFormError = "";
        EndTyping();
        RebuildWifiPreservingScroll();
    }

    private void SubmitWifiPassword()
    {
        var wifi = _c.Wifi;
        var cc = _c.Control;
        string ssid = _wifiFormSsid;
        if (ssid.Length == 0 || wifi.Busy) return;
        var net = wifi.Networks.FirstOrDefault(n => n.Ssid == ssid);
        if (net == null)
        {
            _wifiFormSsid = "";
            _wifiFormError = "";
            RebuildWifiPreservingScroll();
            return;
        }
        if (!cc.WifiOn || !cc.WifiAvailable)
        {
            _wifiFormError = "Wi‑Fi выключен — включите его переключателем выше.";
            UpdateWifiDynamic();
            return;
        }
        string pwd = _wifiPasswordDraft;
        if (net.Secured && (pwd.Length < 8 || pwd.Length > 63))
        {
            _wifiFormError = "Пароль WPA должен содержать от 8 до 63 символов.";
            if (_wifiDyn.FormErrorText != null)
            {
                _wifiDyn.FormErrorText.Text = _wifiFormError;
                _wifiDyn.FormErrorText.Visibility = Visibility.Visible;
            }
            try { _wifiPassBox?.Focus(); } catch { }
            return;
        }

        _wifiFormError = "";
        _wifiPasswordDraft = "";
        _wifiFormSsid = "";
        _wifiLocalError = "";
        _wifiLocalErrorSsid = "";
        _wifiAttemptSsid = net.Ssid;
        EndTyping();
        _ = wifi.ConnectAsync(net, pwd);
        RebuildWifiPreservingScroll();
    }

    // ---------------- динамика ----------------

    public void OnWifiUpdated()
    {
        if (!_expanded || _alertViewItem != null || _tab != (int)TabId.Control || !_ctrlWifiOpen) return;
        UpdateWifiDynamic();
    }

    private void UpdateWifiDynamic()
    {
        if (!_ctrlWifiOpen || _alertViewItem != null || !_expanded || _tab != (int)TabId.Control) return;
        try
        {
            var t = T;
            var cc = _c.Control;
            var wifi = _c.Wifi;
            bool avail = cc.WifiAvailable;
            bool on = cc.WifiOn;

            // Завершилась ли попытка подключения к новой сети с ошибкой — снова открываем поле пароля.
            bool needRebuild = false;
            if (!_wifiBuilding && _wifiAttemptSsid.Length > 0 && !wifi.Busy)
            {
                string att = _wifiAttemptSsid;
                _wifiAttemptSsid = "";
                if (wifi.Error.Length > 0 && wifi.ErrorSsid == att)
                {
                    var an = wifi.Networks.FirstOrDefault(n => n.Ssid == att);
                    if (an != null && an.Secured && !an.HasProfile && !an.IsEnterprise)
                    {
                        _wifiFormSsid = att;
                        _wifiPasswordDraft = "";
                        _wifiFormError = "";
                        needRebuild = true;
                    }
                }
            }

            string sig = ComputeWifiSig(avail, on);
            if (!_wifiBuilding && (sig != _wifiListSig || needRebuild))
            {
                if (!needRebuild && _wifiPassBox != null && _wifiPassBox.IsKeyboardFocusWithin)
                {
                    // не выбиваем пользователя из поля пароля — перестроим список, как только он закончит ввод
                    _wifiListDirty = true;
                }
                else
                {
                    _wifiListDirty = false;
                    RebuildWifiPreservingScroll();
                    return;
                }
            }

            // ---- сводка ----
            var curNet = wifi.Connected && wifi.CurrentSsid.Length > 0 ? wifi.Networks.FirstOrDefault(n => n.Ssid == wifi.CurrentSsid) : null;
            string title, sub;
            bool accentIcon;
            if (!avail)
            {
                title = cc.RadioReady ? "Wi‑Fi недоступен" : "Определение адаптера…";
                sub = cc.RadioReady ? "Беспроводной адаптер не найден или отключён в системе." : "Проверяем беспроводной адаптер.";
                accentIcon = false;
            }
            else if (!on)
            {
                title = "Wi‑Fi выключен";
                sub = "Включите Wi‑Fi, чтобы увидеть доступные сети.";
                accentIcon = false;
            }
            else if (wifi.Busy && wifi.ConnectingSsid.Length > 0)
            {
                title = $"Подключение к «{wifi.ConnectingSsid}»…";
                sub = wifi.Connected && wifi.CurrentSsid.Length > 0 ? $"сейчас подключено: {wifi.CurrentSsid}" : "ожидание ответа сети…";
                accentIcon = true;
            }
            else if (wifi.Connected && wifi.CurrentSsid.Length > 0)
            {
                title = wifi.CurrentSsid;
                sub = $"Подключено · {WifiSecurityLabel(curNet)} · сигнал {wifi.CurrentQuality}%";
                accentIcon = true;
            }
            else
            {
                title = "Нет подключения";
                sub = wifi.Networks.Count == 0 ? "Поиск доступных сетей…" : "Выберите сеть из списка ниже, чтобы подключиться.";
                accentIcon = false;
            }
            SetText(_wifiDyn.StatusTitle, title);
            SetText(_wifiDyn.StatusSub, sub);
            SetBg(_wifiDyn.SummaryIconBox, accentIcon ? A(t.Accent, 0.16) : t.TrackBrush);
            SetFill(_wifiDyn.SummaryIcon, accentIcon ? t.AccentBrush : t.SubBrush);

            // ---- переключатель радиомодуля ----
            if (_wifiDyn.RadioToggle != null)
            {
                var sw = _wifiDyn.RadioToggle;
                if (!cc.RadioBusy && sw.IsChecked != on) sw.SetInitial(on);
                bool can = avail && !cc.RadioBusy;
                SetOpacity(sw, avail ? 1.0 : 0.4);
                if (sw.IsHitTestVisible != can) sw.IsHitTestVisible = can;
                var cur = can ? Cursors.Hand : Cursors.Arrow;
                if (!ReferenceEquals(sw.Cursor, cur)) sw.Cursor = cur;
            }
            // ---- кнопка «Обновить» ----
            if (_wifiDyn.RefreshBtn != null)
            {
                bool can = avail && on;
                SetOpacity(_wifiDyn.RefreshBtn, can ? 1.0 : 0.45);
                if (_wifiDyn.RefreshBtn.IsHitTestVisible != can) _wifiDyn.RefreshBtn.IsHitTestVisible = can;
                var cur = can ? Cursors.Hand : Cursors.Arrow;
                if (!ReferenceEquals(_wifiDyn.RefreshBtn.Cursor, cur)) _wifiDyn.RefreshBtn.Cursor = cur;
            }
            // ---- общий баннер ошибки ----
            if (_wifiDyn.ErrorPanel != null && _wifiDyn.ErrorBanner != null)
            {
                string err = wifi.Error;
                bool rowHas = err.Length > 0 && wifi.ErrorSsid.Length > 0 && _wifiRowsBySsid.ContainsKey(wifi.ErrorSsid);
                bool show = err.Length > 0 && !rowHas;
                SetText(_wifiDyn.ErrorBanner, show ? err : "");
                var vis = show ? Visibility.Visible : Visibility.Collapsed;
                if (_wifiDyn.ErrorPanel.Visibility != vis) _wifiDyn.ErrorPanel.Visibility = vis;
            }

            if (!avail || !on) return; // список и параметры в выключенном состоянии не построены

            // ---- параметры ----
            bool conn = wifi.Connected;
            SetText(_wifiDyn.SecValue, conn ? WifiSecurityLabel(curNet) : "—");
            SetText(_wifiDyn.SignalValue, conn ? $"{wifi.CurrentQuality}%" : "—");
            SetText(_wifiDyn.Ipv4Value, conn && wifi.IPv4.Length > 0 ? wifi.IPv4 : "—");
            SetText(_wifiDyn.GwValue, conn && wifi.Gateway.Length > 0 ? wifi.Gateway : "—");
            SetText(_wifiDyn.MacValue, wifi.MacAddress.Length > 0 ? wifi.MacAddress : "—");
            SetText(_wifiDyn.AdapterValue, wifi.AdapterName.Length > 0 ? wifi.AdapterName : "—");

            // ---- список ----
            if (_wifiDyn.ListInfo != null)
            {
                int n = wifi.Networks.Count;
                SetText(_wifiDyn.ListInfo, wifi.Busy && wifi.ConnectingSsid.Length > 0
                    ? "подключение…"
                    : n == 0 ? "поиск сетей…" : $"{n} {WifiNetsWord(n)} · нажмите для подключения");
            }
            if (_wifiDyn.EmptyPanel != null && _wifiDyn.EmptyText != null)
            {
                bool empty = wifi.Networks.Count == 0;
                var vis = empty ? Visibility.Visible : Visibility.Collapsed;
                if (_wifiDyn.EmptyPanel.Visibility != vis) _wifiDyn.EmptyPanel.Visibility = vis;
                if (empty)
                {
                    SetText(_wifiDyn.EmptyText, wifi.Busy && wifi.ConnectingSsid.Length > 0
                        ? "Подключение…"
                        : (wifi.LastListError != 0 && wifi.LastListError != 1168
                            ? $"Не удалось получить список сетей (код {wifi.LastListError}). Нажмите «Обновить»."
                            : "Поиск доступных сетей… Если сети не появились, нажмите «Обновить»."));
                }
            }
            foreach (var row in _wifiRows)
            {
                var net = wifi.Networks.FirstOrDefault(x => x.Ssid == row.Ssid);
                if (net != null) ApplyWifiRowDynamic(row, net);
            }

            // ---- ошибка/подсказка в форме пароля ----
            if (_wifiDyn.FormErrorText != null)
            {
                string ferr = _wifiFormError;
                if (ferr.Length == 0 && wifi.Error.Length > 0 && _wifiFormSsid.Length > 0 && wifi.ErrorSsid == _wifiFormSsid) ferr = wifi.Error;
                SetText(_wifiDyn.FormErrorText, ferr);
                var vis = ferr.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (_wifiDyn.FormErrorText.Visibility != vis) _wifiDyn.FormErrorText.Visibility = vis;
            }
        }
        catch (Exception ex) { Log.Error("Wi‑Fi: интерфейс", ex); }
    }
}
