using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TopIsland.Services;

namespace TopIsland.UI;

public sealed partial class IslandWindow
{
    private bool _ctrlAudioOpen;
    private string _audioViewSig = "";
    private string _audioError = "";
    private DateTime _audioErrorAt = default;

    // ================= ЗВУК: ВЫБОР УСТРОЙСТВ ВЫВОДА И ВВОДА =================

    private void OpenAudioView()
    {
        ResetWifiView();
        ResetBtView();
        _ctrlVendorOpen = false;
        _ctrlAudioOpen = true;
        _audioViewSig = "";
        _audioError = "";
        _audioErrorAt = default;
        _c.Audio.RefreshRouting(force: true);
        RefreshCardBody(force: true);
        MeasureCardNow();
        try { _bodyScroll.ScrollToTop(); } catch { }
    }

    private void CloseAudioView()
    {
        _ctrlAudioOpen = false;
        _audioViewSig = "";
        RefreshCardBody(force: true);
        MeasureCardNow();
        try { _bodyScroll.ScrollToTop(); } catch { }
    }

    /// <summary>Сброс экрана звука при уходе с вкладки «Центр управления» или сворачивании карточки.</summary>
    private void ResetAudioView()
    {
        _ctrlAudioOpen = false;
        _audioViewSig = "";
        _audioError = "";
        _audioErrorAt = default;
    }

    /// <summary>Переключает устройство вывода/ввода по умолчанию и перерисовывает экран звука.</summary>
    private void SelectAudioEndpoint(AudioEndpointInfo ep)
    {
        if (ep == null || !ep.IsActive || ep.IsDefault) return;
        if (_c.Audio.SetDefaultEndpoint(ep.Id, ep.IsRender, out string err))
        {
            _audioError = "";
            _audioErrorAt = default;
        }
        else
        {
            _audioError = string.IsNullOrWhiteSpace(err) ? "Не удалось переключить устройство" : err;
            _audioErrorAt = DateTime.UtcNow;
        }
        _audioViewSig = "";
        RebuildAudioPreservingScroll();
    }

    private void RebuildAudioPreservingScroll()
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
            }), System.Windows.Threading.DispatcherPriority.Background);
        }
        catch { }
    }

    private static string ComputeAudioSig(AudioRoutingInfo r)
    {
        var sb = new StringBuilder();
        foreach (var e in r.Outputs)
            sb.Append('O').Append(e.Id).Append('|').Append(e.IsDefault ? '1' : '0').Append(e.IsActive ? '1' : '0').Append(';');
        foreach (var e in r.Inputs)
            sb.Append('I').Append(e.Id).Append('|').Append(e.IsDefault ? '1' : '0').Append(e.IsActive ? '1' : '0').Append(';');
        return sb.ToString();
    }

    private static string AudioIconFor(AudioEndpointInfo? e)
    {
        if (e == null) return Icons.Devices;
        if (!e.IsRender) return Icons.Mic;
        string n = e.Name.ToLowerInvariant();
        if (n.Contains("head") || n.Contains("науш") || n.Contains("wh700") || n.Contains("buds")
            || n.Contains("airpods") || n.Contains("edifier") || n.Contains("hdmi"))
            return Icons.Headset;
        return Icons.Volume;
    }

    private static string AudioEndpointSub(AudioEndpointInfo e)
    {
        string s = e.IsActive ? "активно" : "отключено";
        if (e.IsDefault) s += " · устройство по умолчанию";
        else s += e.IsRender ? " · вывод" : " · ввод";
        return s;
    }

    private void AddAudioEndpointRow(Panel parent, AudioEndpointInfo? ep, string caption, string emptySub, bool summary)
    {
        var t = T;
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        string iconData = ep != null ? AudioIconFor(ep) : Icons.Devices;
        double box = summary ? 36 : 32;
        var iconBox = new Border
        {
            Width = box, Height = box, CornerRadius = new CornerRadius(summary ? 11 : 10),
            Background = ep != null ? A(t.Accent, 0.14) : t.TrackBrush,
            Child = Icons.Make(iconData, summary ? 18 : 16, ep != null ? t.AccentBrush : t.SubBrush),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), IsHitTestVisible = false,
        };
        g.Children.Add(iconBox);

        var sp = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        if (!string.IsNullOrEmpty(caption))
        {
            sp.Children.Add(Ui.Text(caption, 10, t.SubBrush, FontWeights.SemiBold));
        }
        var name = Ui.Text(ep != null ? ep.Name : "Не выбрано", summary ? 13 : 12.5, ep != null ? t.TextBrush : t.SubBrush, FontWeights.SemiBold);
        if (!string.IsNullOrEmpty(caption)) name.Margin = new Thickness(0, 1, 0, 0);
        sp.Children.Add(name);
        var sub = Ui.Text(ep != null ? AudioEndpointSub(ep) : emptySub, 10.5, t.SubBrush, FontWeights.Medium);
        sub.Margin = new Thickness(0, 1, 0, 0);
        sp.Children.Add(sub);
        Grid.SetColumn(sp, 1);
        g.Children.Add(sp);

        if (ep != null)
        {
            var badges = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            if (ep.IsDefault && !summary)
                badges.Children.Add(Chip("ПО УМОЛЧАНИЮ", A(t.Accent, 0.16), t.AccentBrush, 8.5, 7, 3));
            if (!ep.IsActive)
            {
                var off = Chip("ОТКЛЮЧЕНО", A(t.Text, 0.08), t.SubBrush, 8.5, 7, 3);
                if (badges.Children.Count > 0) off.Margin = new Thickness(0, 4, 0, 0);
                badges.Children.Add(off);
            }
            else if (!summary && !ep.IsDefault)
            {
                badges.Children.Add(Chip("ВЫБРАТЬ", A(t.Text, 0.07), t.TextBrush, 8.5, 7, 3));
            }
            Grid.SetColumn(badges, 2);
            g.Children.Add(badges);
        }
        parent.Children.Add(g);
    }

    private FrameworkElement BuildAudioDeviceList(List<AudioEndpointInfo> list, bool render)
    {
        var t = T;
        var sp = new StackPanel { Orientation = Orientation.Vertical };
        if (list.Count == 0)
        {
            sp.Children.Add(Ui.Text(render ? "Устройства вывода не найдены" : "Устройства ввода не найдены", 12, t.SubBrush, FontWeights.Medium));
        }
        else
        {
            for (int i = 0; i < list.Count; i++)
            {
                var ep = list[i];
                var row = new StackPanel { Orientation = Orientation.Vertical };
                AddAudioEndpointRow(row, ep, "", "—", false);
                FrameworkElement item;
                if (!ep.IsActive)
                {
                    // Отключённое в Windows устройство выбрать нельзя — показываем приглушённо.
                    item = Panel(row, 12, new Thickness(9, 8, 9, 8), Brushes.Transparent, A(t.Text, 0.05), 1);
                    item.Opacity = 0.62;
                }
                else if (ep.IsDefault)
                {
                    item = Panel(row, 12, new Thickness(9, 8, 9, 8), A(t.Accent, 0.10), A(t.Accent, 0.32), 1);
                }
                else
                {
                    item = Ui.Pressable(row, () => SelectAudioEndpoint(ep), Brushes.Transparent, A(t.Accent, 0.10), 12,
                        new Thickness(9, 8, 9, 8), A(t.Text, 0.06), 1, 0.985);
                }
                if (i > 0) item.Margin = new Thickness(0, 6, 0, 0);
                sp.Children.Add(item);
            }
        }
        return Panel(sp, 16, new Thickness(9, 9, 9, 9));
    }

    private FrameworkElement BuildAudioView()
    {
        var t = T;
        var routing = _c.Audio.RefreshRouting(force: true);
        _audioViewSig = ComputeAudioSig(routing);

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
        var back = Ui.Pressable(backSp, CloseAudioView, t.InnerBrush, t.TrackBrush, 11, new Thickness(6, 8, 12, 8), t.BorderBrush, 1);
        back.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(back);

        var titleSp = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
        titleSp.Children.Add(Ui.Text("Звук", 14.5, t.TextBrush, FontWeights.Bold, Ui.DisplayFont));
        titleSp.Children.Add(Ui.Text("выбор устройства вывода и ввода", 10.5, t.SubBrush, FontWeights.Medium));
        Grid.SetColumn(titleSp, 1);
        top.Children.Add(titleSp);

        var refSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var refIcon = Icons.Make(Icons.Refresh, 14, t.TextBrush);
        refIcon.Margin = new Thickness(0, 0, 6, 0);
        refSp.Children.Add(refIcon);
        refSp.Children.Add(Ui.Text("Обновить", 12, t.TextBrush, FontWeights.SemiBold));
        var refresh = Ui.Pressable(refSp, () =>
        {
            _c.Audio.RefreshRouting(force: true);
            _audioViewSig = "";
            RebuildAudioPreservingScroll();
        }, t.InnerBrush, t.TrackBrush, 11, new Thickness(10, 8, 12, 8), t.BorderBrush, 1);
        refresh.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(refresh, 2);
        top.Children.Add(refresh);
        root.Children.Add(top);

        if (!string.IsNullOrEmpty(_audioError) && (DateTime.UtcNow - _audioErrorAt).TotalSeconds < 12)
        {
            var errText = Ui.Text(_audioError, 11, t.AccentBrush, FontWeights.SemiBold, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 15);
            var errPanel = Panel(errText, 12, new Thickness(12, 8, 12, 8), A(t.Accent, 0.12), A(t.Accent, 0.32), 1);
            errPanel.Margin = new Thickness(0, 10, 0, 0);
            root.Children.Add(errPanel);
        }

        // ---- сводка: куда идёт выход и откуда вход по умолчанию ----
        root.Children.Add(Spacer(12));
        var sum = new StackPanel { Orientation = Orientation.Vertical };
        AddAudioEndpointRow(sum, routing.DefaultOutput, "ВЫХОД ПО УМОЛЧАНИЮ", "Устройство вывода не выбрано", true);
        sum.Children.Add(new Border { Height = 1, Background = A(t.Text, 0.07), Margin = new Thickness(0, 9, 0, 9) });
        AddAudioEndpointRow(sum, routing.DefaultInput, "ВХОД ПО УМОЛЧАНИЮ", "Устройство ввода не выбрано", true);
        root.Children.Add(Panel(sum, 16, new Thickness(11, 10, 11, 10), A(t.Accent, 0.08), A(t.Accent, 0.28), 1));

        // ---- все выходы ----
        root.Children.Add(Spacer(14));
        root.Children.Add(SectionTitle("Выход", routing.Outputs.Count + " устр."));
        root.Children.Add(BuildAudioDeviceList(routing.Outputs, true));

        // ---- все входы ----
        root.Children.Add(Spacer(14));
        root.Children.Add(SectionTitle("Вход", routing.Inputs.Count + " устр."));
        root.Children.Add(BuildAudioDeviceList(routing.Inputs, false));

        var foot = Ui.Text("Нажмите на активное устройство, чтобы сделать его устройством по умолчанию. Акцентом отмечен текущий выбор; список обновляется при подключении устройств.", 10, t.SubBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None);
        foot.TextAlignment = TextAlignment.Center;
        foot.Margin = new Thickness(10, 12, 10, 2);
        root.Children.Add(foot);

        return root;
    }

    // ---------------- сводка маршрутизации на вкладке «Центр управления» ----------------

    private FrameworkElement BuildAudioSummaryRow(bool render, out TextBlock name, out TextBlock sub)
    {
        var t = T;
        var g = new Grid { Cursor = Cursors.Hand, Background = Brushes.Transparent, Margin = new Thickness(-2, 0, -2, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var iconBox = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(10), Background = t.TrackBrush,
            Child = Icons.Make(render ? Icons.Volume : Icons.Mic, 16, t.TextBrush),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0), IsHitTestVisible = false,
        };
        g.Children.Add(iconBox);

        var sp = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(Ui.Text(render ? "Выход" : "Вход", 10, t.SubBrush, FontWeights.SemiBold));
        name = Ui.Text("…", 12.5, t.TextBrush, FontWeights.SemiBold);
        sp.Children.Add(name);
        sub = Ui.Text("…", 10, t.SubBrush, FontWeights.Medium);
        sp.Children.Add(sub);
        Grid.SetColumn(sp, 1);
        g.Children.Add(sp);
        g.MouseLeftButtonUp += (_, e) => { OpenAudioView(); e.Handled = true; };
        return g;
    }

    private void AppendAudioRoutingSummary(StackPanel sp)
    {
        var t = T;
        sp.Children.Add(new Border { Height = 1, Background = A(t.Text, 0.07), Margin = new Thickness(2, 10, 2, 8) });

        var head = new Grid { Margin = new Thickness(2, 0, 0, 7) };
        var lab = Ui.Text("Куда идёт звук", 11.5, t.SubBrush, FontWeights.SemiBold);
        lab.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(lab);
        var btnSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        btnSp.Children.Add(Ui.Text("Все устройства", 11, t.AccentBrush, FontWeights.SemiBold));
        var ch = Icons.Make(Icons.ChevronRight, 13, t.AccentBrush);
        ch.Margin = new Thickness(1, 0, 0, 0);
        btnSp.Children.Add(ch);
        var allBtn = Ui.Pressable(btnSp, OpenAudioView, Brushes.Transparent, A(t.Accent, 0.12), 8, new Thickness(6, 4, 6, 4));
        allBtn.HorizontalAlignment = HorizontalAlignment.Right;
        allBtn.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(allBtn);
        sp.Children.Add(head);

        sp.Children.Add(BuildAudioSummaryRow(true, out _dyn.AudioOutName, out _dyn.AudioOutSub));
        sp.Children.Add(new Border { Height = 7, Background = Brushes.Transparent });
        sp.Children.Add(BuildAudioSummaryRow(false, out _dyn.AudioInName, out _dyn.AudioInSub));
    }

    private void UpdateAudioSummaryDynamic()
    {
        if (_dyn.AudioOutName == null && _dyn.AudioInName == null) return;
        var t = T;
        var r = _c.Audio.RefreshRouting();
        if (_dyn.AudioOutName != null)
        {
            var o = r.DefaultOutput;
            SetText(_dyn.AudioOutName, o != null ? o.Name : "Не выбрано");
            SetFg(_dyn.AudioOutName, o != null ? t.TextBrush : t.SubBrush);
            SetText(_dyn.AudioOutSub, o != null
                    ? "по умолчанию · " + (o.IsActive ? "активно" : "отключено") + " · устройств: " + r.Outputs.Count
                    : "устройство вывода не найдено");
        }
        if (_dyn.AudioInName != null)
        {
            var i = r.DefaultInput;
            SetText(_dyn.AudioInName, i != null ? i.Name : "Не выбрано");
            SetFg(_dyn.AudioInName, i != null ? t.TextBrush : t.SubBrush);
            SetText(_dyn.AudioInSub, i != null
                    ? "по умолчанию · " + (i.IsActive ? "активно" : "отключено") + " · устройств: " + r.Inputs.Count
                    : "устройство ввода не найдено");
        }
    }

    private void UpdateAudioDynamic()
    {
        if (!_ctrlAudioOpen || _alertViewItem != null || !_expanded || _tab != (int)TabId.Control) return;
        try
        {
            var r = _c.Audio.RefreshRouting();
            if (ComputeAudioSig(r) != _audioViewSig) RebuildAudioPreservingScroll();
        }
        catch (Exception ex) { Log.Error("Звук: динамика", ex); }
    }
}
