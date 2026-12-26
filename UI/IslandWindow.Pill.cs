using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using TopIsland.Services;

namespace TopIsland.UI;

public sealed partial class IslandWindow
{
    private sealed class PillDyn
    {
        public TextBlock? Time, Date, Weather;
        public WeatherGlyph? Glyph;
        // перенесённые из системного трея индикаторы: раскладка, сеть, звук, батарея
        public TextBlock? Lang, VolText, BatText;
        public Path? WifiIcon, VolIcon, BatIcon;
        public TextBlock? MediaTitle, MediaSub, MediaTime;
        public Run? MediaTimeCur, MediaTimeDur;
        public EqBars? Eq;
        public TextBlock? TimerBig, TimerSmall, SwBig, SwSmall;
        public TextBlock? AlTitle, AlBody, AlEyebrow, AlTime;
        public TextBlock? GmGpu, GmCpu, GmRam, GmPing, GmClock;
        // Кэш применённых состояний: не трогаем свойства WPF, если ничего не изменилось.
        public int DateDay = -1, NetSig = -1, BatSig = -1, VolSig = -1;
    }

    private PillDyn _pill = new();
    private ProgressBarLite? _pillProgress;
    private bool _timerEngaged;
    private long _pillNetNextAt, _pillBatNextAt, _pillVolNextAt;
    // Горячая пара Idle ↔ Compact (переключение окон): готовые визуалы переиспользуются
    // без пересоздания дерева WPF на каждой смене активного приложения.
    private PillDyn? _idlePillDyn, _compactPillDyn;
    private FrameworkElement? _idlePillVisual, _compactPillVisual;
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private void InvalidatePillCache()
    {
        _idlePillVisual = null;
        _compactPillVisual = null;
        _idlePillDyn = null;
        _compactPillDyn = null;
    }

    private void ActivateCachedPill(FrameworkElement visual, PillDyn dyn)
    {
        _pill = dyn;
        if (_idlePillVisual != null)
            _idlePillVisual.Visibility = ReferenceEquals(_idlePillVisual, visual) ? Visibility.Visible : Visibility.Collapsed;
        if (_compactPillVisual != null)
            _compactPillVisual.Visibility = ReferenceEquals(_compactPillVisual, visual) ? Visibility.Visible : Visibility.Collapsed;
        // Убираем из дерева только посторонние (некэшированные) визуалы; второй кэш остаётся
        // подключённым, но Collapsed — возврат к нему не требует повторной сборки.
        for (int i = _pillRoot.Children.Count - 1; i >= 0; i--)
        {
            var ch = _pillRoot.Children[i];
            if (!ReferenceEquals(ch, visual) && !ReferenceEquals(ch, _idlePillVisual) && !ReferenceEquals(ch, _compactPillVisual))
                _pillRoot.Children.RemoveAt(i);
        }
        if (!_pillRoot.Children.Contains(visual)) _pillRoot.Children.Add(visual);
    }

    private static string DateLabel(DateTime now)
    {
        try
        {
            string s = now.ToString("ddd, d MMM", Ru).Replace(".", "");
            return s;
        }
        catch { return now.ToString("dd.MM"); }
    }

    private void RebuildPill()
    {
        var t = T;
        // Старый эквалайзер мог остаться активным: останавливаем его таймер до замены.
        if (_pill.Eq != null) _pill.Eq.Active = false;
        _pillProgress = null;
        _pillRoot.Background = ClearBrush;
        _pillSig = "";

        if (_pillKind == PillKind.Idle)
        {
            if (_idlePillVisual == null || _idlePillDyn == null)
            {
                _idlePillDyn = new PillDyn();
                // Первый показ нового визуала — сразу обновить все индикаторы без ожидания троттлов.
                _pillNetNextAt = 0;
                _pillVolNextAt = 0;
                _pillBatNextAt = 0;
                _idlePillVisual = BuildIdlePill(t, _idlePillDyn);
            }
            ActivateCachedPill(_idlePillVisual, _idlePillDyn);
            UpdatePillDynamic();
            return;
        }

        if (_pillKind == PillKind.Compact)
        {
            if (_compactPillVisual == null || _compactPillDyn == null)
            {
                _compactPillDyn = new PillDyn();
                _compactPillVisual = BuildCompactPill(t);
            }
            ActivateCachedPill(_compactPillVisual, _compactPillDyn);
            UpdatePillDynamic();
            return;
        }

        _pill = new PillDyn();
        _pillRoot.Children.Clear();
        FrameworkElement content = _pillKind switch
        {
            PillKind.Media => BuildMediaPill(t),
            PillKind.Alert => BuildAlertPill(t),
            PillKind.Timer => BuildTimerPill(t),
            PillKind.Stopwatch => BuildStopwatchPill(t),
            PillKind.Game => BuildGamePill(t),
            _ => BuildIdlePill(t, _pill),
        };
        _pillRoot.Children.Add(content);
        UpdatePillDynamic();
    }

    private FrameworkElement BuildIdlePill(ThemeRuntime t, PillDyn d)
    {
        var now = DateTime.Now;
        var dot = new Ellipse { Width = 8, Height = 8, Fill = t.AccentBrush, VerticalAlignment = VerticalAlignment.Center };
        d.Time = Ui.Text(now.ToString("HH:mm"), 17, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        d.Date = Ui.Text(DateLabel(now), 12.5, t.SubBrush, FontWeights.Medium);
        var sep = new Ellipse { Width = 3, Height = 3, Fill = t.SubBrush, Opacity = 0.5, VerticalAlignment = VerticalAlignment.Center };

        d.Glyph = new WeatherGlyph { Width = 19, Height = 19, Size = 19, Category = _c.Weather.Current.Category, Margin = new Thickness(0, 0, 3, 0) };
        d.Weather = Ui.Text(_c.Weather.Current.TempText, 12.5, t.SubBrush, FontWeights.Medium);

        var weather = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        weather.Children.Add(d.Glyph);
        weather.Children.Add(d.Weather);

        // Правая группа — бывшие индикаторы системного трея (сам трей свёрнут до одной стрелки).
        var divider = new Border
        {
            Width = 1, Height = 15, Background = A(t.Subtext, 0.22),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
        };
        d.Lang = Ui.Text(TrayIndicators.KeyboardLayoutLabel(), 11.5, t.SubBrush, FontWeights.SemiBold);
        d.Lang.VerticalAlignment = VerticalAlignment.Center;
        d.Lang.Margin = new Thickness(0, 0, 9, 0);
        d.Lang.MinWidth = 26;
        d.Lang.TextAlignment = TextAlignment.Center;

        d.WifiIcon = Icons.Make(Icons.Wifi, 15, t.TextBrush);
        d.WifiIcon.Margin = new Thickness(0, 0, 9, 0);

        d.VolIcon = Icons.Make(Icons.Volume, 15, t.TextBrush);
        d.VolIcon.Margin = new Thickness(0, 0, 3, 0);
        d.VolText = Ui.Text("—", 12, t.SubBrush, FontWeights.SemiBold, Ui.DisplayFont);
        d.VolText.VerticalAlignment = VerticalAlignment.Center;
        d.VolText.Margin = new Thickness(0, 0, 9, 0);
        var vol = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        vol.Children.Add(d.VolIcon);
        vol.Children.Add(d.VolText);

        // На настольном ПК без батареи индикатор не показываем вовсе.
        bool hasBattery = TrayIndicators.TryGetBattery(out _, out _);
        StackPanel? bat = null;
        if (hasBattery)
        {
            d.BatIcon = Icons.Make(Icons.Battery, 18, t.TextBrush);
            d.BatIcon.Margin = new Thickness(0, 0, 3, 0);
            d.BatText = Ui.Text("—", 12, t.SubBrush, FontWeights.SemiBold, Ui.DisplayFont);
            d.BatText.VerticalAlignment = VerticalAlignment.Center;
            bat = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            bat.Children.Add(d.BatIcon);
            bat.Children.Add(d.BatText);
        }

        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        void Add(UIElement e, double gap = 9)
        {
            if (e is FrameworkElement fe) fe.Margin = new Thickness(0, 0, gap, 0);
            row.Children.Add(e);
        }
        Add(dot); Add(d.Time); Add(sep); Add(d.Date); Add(weather, 10);
        row.Children.Add(divider);
        row.Children.Add(d.Lang);
        row.Children.Add(d.WifiIcon);
        row.Children.Add(vol);
        if (bat != null) row.Children.Add(bat);
        var g = new Grid();
        g.Children.Add(row);
        return g;
    }

    private FrameworkElement BuildMediaPill(ThemeRuntime t)
    {
        var m = _c.Media.Current;
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3) });

        var row = new Grid { Margin = new Thickness(6, 0, 14, 2), VerticalAlignment = VerticalAlignment.Center };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var art = Ui.RoundImage(m.Art, 34, 11, t.Brush(ThemeRuntime.WithAlpha(t.Accent, 0.16)),
            Icons.Make(Icons.Music, 18, t.AccentBrush));
        art.VerticalAlignment = VerticalAlignment.Center;
        art.Margin = new Thickness(0, 0, 10, 0);
        Grid.SetColumn(art, 0);
        row.Children.Add(art);

        var texts = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        _pill.MediaTitle = Ui.Text(string.IsNullOrWhiteSpace(m.Title) ? "Без названия" : m.Title, 13.5, t.TextBrush, FontWeights.SemiBold);
        _pill.MediaSub = Ui.Text(MediaSubLine(m), 11.5, t.SubBrush, FontWeights.Medium);
        _pill.MediaSub.Margin = new Thickness(0, 1, 0, 0);
        texts.Children.Add(_pill.MediaTitle);
        texts.Children.Add(_pill.MediaSub);
        Grid.SetColumn(texts, 1);
        row.Children.Add(texts);

        _pill.Eq = new EqBars { Width = 22, Height = 18, BarBrush = t.AccentBrush, Active = m.IsPlaying, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_pill.Eq, 2);
        row.Children.Add(_pill.Eq);

        _pill.MediaTime = Ui.Text("", 12, t.SubBrush, FontWeights.SemiBold, Ui.DisplayFont);
        _pill.MediaTime.VerticalAlignment = VerticalAlignment.Center;
        _pill.MediaTime.MinWidth = 30;
        _pill.MediaTime.TextAlignment = TextAlignment.Right;
        _pill.MediaTime.Margin = new Thickness(8, 0, 0, 0);
        Typography.SetNumeralAlignment(_pill.MediaTime, FontNumeralAlignment.Tabular);
        _pill.MediaTimeCur = new Run("0:00") { Foreground = t.TextBrush };
        _pill.MediaTimeDur = new Run("") { Foreground = t.SubBrush };
        _pill.MediaTime.Inlines.Add(_pill.MediaTimeCur);
        _pill.MediaTime.Inlines.Add(_pill.MediaTimeDur);
        Grid.SetColumn(_pill.MediaTime, 3);
        row.Children.Add(_pill.MediaTime);

        Grid.SetRow(row, 0);
        grid.Children.Add(row);

        _pillProgress = new ProgressBarLite
        {
            Height = 3,
            BarHeight = 3,
            Margin = new Thickness(16, 0, 16, 3),
            VerticalAlignment = VerticalAlignment.Bottom,
            TrackBrush = t.Brush(ThemeRuntime.WithAlpha(t.Accent, 0.20)),
            FillBrush = t.AccentBrush,
        };
        Grid.SetRow(_pillProgress, 1);
        grid.Children.Add(_pillProgress);

        _pillSig = "media|" + m.TrackKey + "|" + m.ArtKey;
        return grid;
    }

    private static string MediaSubLine(MediaSnapshot m)
    {
        string artist = string.IsNullOrWhiteSpace(m.Artist) ? "" : m.Artist;
        string app = string.IsNullOrWhiteSpace(m.AppName) ? "" : m.AppName;
        if (artist.Length == 0) return app.Length == 0 ? "Сейчас играет" : app;
        if (app.Length == 0) return artist;
        return artist + " · " + app;
    }

    private FrameworkElement BuildTimerPill(ThemeRuntime t)
    {
        var g = new Grid();
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        var chip = Ui.Round(t.Brush(ThemeRuntime.WithAlpha(t.Accent, 0.16)), 10, Icons.Make(Icons.Timer, 17, t.AccentBrush));
        chip.Width = 30; chip.Height = 30; chip.Margin = new Thickness(0, 0, 10, 0);
        row.Children.Add(chip);

        _pill.TimerBig = Ui.Text("05:00", 18, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        _pill.TimerBig.Margin = new Thickness(0, 0, 10, 0);
        row.Children.Add(_pill.TimerBig);

        _pill.TimerSmall = Ui.Text("Таймер", 11.5, t.SubBrush, FontWeights.Medium);
        row.Children.Add(_pill.TimerSmall);

        g.Children.Add(row);
        return g;
    }

    private FrameworkElement BuildStopwatchPill(ThemeRuntime t)
    {
        var g = new Grid();
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        var chip = Ui.Round(t.Brush(ThemeRuntime.WithAlpha(t.Accent, 0.16)), 10, Icons.Make(Icons.Timer, 17, t.AccentBrush));
        chip.Width = 30; chip.Height = 30; chip.Margin = new Thickness(0, 0, 10, 0);
        row.Children.Add(chip);

        _pill.SwBig = Ui.Text("00:00.0", 17.5, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        _pill.SwBig.Margin = new Thickness(0, 0, 10, 0);
        row.Children.Add(_pill.SwBig);

        _pill.SwSmall = Ui.Text("Секундомер", 11.5, t.SubBrush, FontWeights.Medium);
        row.Children.Add(_pill.SwSmall);

        g.Children.Add(row);
        return g;
    }

    private FrameworkElement BuildAlertPill(ThemeRuntime t)
    {
        var a = _c.CurrentAlert;
        if (a == null) return BuildIdlePill(t, _pill);

        var g = new Grid { Margin = new Thickness(8, 0, 14, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var color = Color.FromArgb((byte)(a.AvatarColor >> 24), (byte)(a.AvatarColor >> 16), (byte)(a.AvatarColor >> 8), (byte)a.AvatarColor);
        Border av;
        if (a.Kind == AlertKind.ReminderDue)
            av = Ui.Round(t.Brush(ThemeRuntime.WithAlpha(t.Accent, 0.18)), 19, Icons.Make(Icons.Bell, 19, t.AccentBrush));
        else if (a.Kind == AlertKind.TimerDone)
            av = Ui.Round(t.Brush(ThemeRuntime.WithAlpha(t.Accent, 0.18)), 19, Icons.Make(Icons.Timer, 19, t.AccentBrush));
        else
            av = Ui.CircleAvatar(a.Avatar, a.AvatarLetter, color, 38);
        av.Width = 38; av.Height = 38;
        av.VerticalAlignment = VerticalAlignment.Center;
        av.Margin = new Thickness(0, 0, 10, 0);
        Grid.SetColumn(av, 0);
        g.Children.Add(av);

        var stack = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        var top = new Grid();
        _pill.AlEyebrow = Ui.Text(string.IsNullOrWhiteSpace(a.Eyebrow) ? "Уведомление" : a.Eyebrow, 10.5, t.AccentBrush, FontWeights.SemiBold);
        _pill.AlTime = Ui.Text(a.Time.ToString("HH:mm"), 10.5, t.SubBrush, FontWeights.Medium);
        _pill.AlTime.HorizontalAlignment = HorizontalAlignment.Right;
        _pill.AlTime.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(_pill.AlEyebrow);
        top.Children.Add(_pill.AlTime);
        stack.Children.Add(top);

        _pill.AlTitle = Ui.Text(string.IsNullOrWhiteSpace(a.Title) ? "Уведомление" : a.Title, 13.5, t.TextBrush, FontWeights.SemiBold);
        _pill.AlTitle.Margin = new Thickness(0, 1, 0, 0);
        _pill.AlBody = Ui.Text(a.Body ?? "", 11.5, t.SubBrush, FontWeights.Medium);
        _pill.AlBody.Margin = new Thickness(0, 1, 0, 0);
        _pill.AlBody.Visibility = string.IsNullOrWhiteSpace(a.Body) ? Visibility.Collapsed : Visibility.Visible;
        stack.Children.Add(_pill.AlTitle);
        stack.Children.Add(_pill.AlBody);

        Grid.SetColumn(stack, 1);
        g.Children.Add(stack);

        _pillSig = "alert|" + a.Id + "|" + a.Title + "|" + a.Body;
        return g;
    }

    private FrameworkElement BuildCompactPill(ThemeRuntime t)
    {
        // Маленький «язычок» у верхней кромки: не мешает вкладкам браузера и другим окнам, клик открывает карточку.
        // Размер совпадает с видимой полоской (30×4 DIP): вне неё в layered-окне нет непрозрачных пикселей.
        var g = new Grid();
        var bar = Ui.Round(t.Brush(ThemeRuntime.WithAlpha(t.Accent, 0.9)), 2, null);
        bar.Width = 30;
        bar.Height = 4;
        bar.HorizontalAlignment = HorizontalAlignment.Center;
        bar.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(bar);
        _pillSig = "compact";
        return g;
    }

    private FrameworkElement BuildGamePill(ThemeRuntime t)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var icon = Icons.Make(Icons.Gamepad, 17, t.AccentBrush);
        icon.Margin = new Thickness(0, 0, 9, 0);
        row.Children.Add(icon);

        void Metric(string label, out TextBlock val)
        {
            var lab = Ui.Text(label, 10.5, t.SubBrush, FontWeights.SemiBold, opacity: 0.85);
            lab.Margin = new Thickness(0, 0, 4, 0);
            lab.VerticalAlignment = VerticalAlignment.Center;
            val = Ui.Text("—", 12.5, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
            val.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(lab);
            row.Children.Add(val);
        }
        void Gap()
        {
            var d = new Ellipse { Width = 3, Height = 3, Fill = t.SubBrush, Opacity = 0.45, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 9, 0) };
            row.Children.Add(d);
        }

        Metric("GPU", out _pill.GmGpu); Gap();
        Metric("CPU", out _pill.GmCpu); Gap();
        Metric("RAM", out _pill.GmRam); Gap();
        Metric("Ping", out _pill.GmPing); Gap();
        _pill.GmClock = Ui.Text(DateTime.Now.ToString("HH:mm"), 12.5, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        _pill.GmClock.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(_pill.GmClock);

        var g = new Grid();
        g.Children.Add(row);
        return g;
    }

    private void UpdatePillDynamic(bool force = false)
    {
        try
        {
            var now = DateTime.Now;
            var t = T;
            switch (_pillKind)
            {
                case PillKind.Idle:
                    SetText(_pill.Time, now.ToString("HH:mm"));
                    int dayKey = now.Year * 1000 + now.DayOfYear;
                    if (_pill.Date != null && _pill.DateDay != dayKey)
                    {
                        _pill.DateDay = dayKey;
                        SetText(_pill.Date, DateLabel(now));
                    }
                    var w = _c.Weather.Current;
                    SetText(_pill.Weather, w.TempText);
                    _pill.Glyph?.SetCategory(w.HasData ? w.Category : "cloud");

                    // раскладка клавиатуры активного окна (дёшево: 3 вызова WinAPI + кэш культур)
                    SetText(_pill.Lang, TrayIndicators.KeyboardLayoutLabel());

                    long tickNow = Environment.TickCount64;
                    // сеть: Wi‑Fi (как в трее) + признак наличия интернета; перечисление интерфейсов — не чаще раза в 3 с
                    var cc = _c.Control;
                    if (force || tickNow >= _pillNetNextAt)
                    {
                        _pillNetNextAt = tickNow + 3000;
                        bool netOk = (cc.WifiAvailable && cc.WifiOn) || TrayIndicators.HasInternet();
                        int netSig = netOk ? 1 : 0;
                        if (netSig != _pill.NetSig)
                        {
                            _pill.NetSig = netSig;
                            if (_pill.WifiIcon != null)
                            {
                                SetFill(_pill.WifiIcon, t.TextBrush);
                                SetOpacity(_pill.WifiIcon, netOk ? 0.9 : 0.32);
                            }
                        }
                    }

                    // громкость (состояние меняем только при изменении; проценты — по факту отличия текста)
                    var audio = _c.Audio;
                    if (_pill.VolIcon != null && _pill.VolText != null && (force || tickNow >= _pillVolNextAt))
                    {
                        _pillVolNextAt = tickNow + 900;
                        int volState; string volText;
                        if (audio.Available)
                        {
                            int vol = (int)Math.Round(audio.Volume * 100);
                            bool muted = audio.IsMuted || vol <= 0;
                            volState = muted ? 2 : 1;
                            volText = muted ? "0%" : $"{vol}%";
                        }
                        else
                        {
                            volState = 0;
                            volText = "—";
                        }
                        if (volState != _pill.VolSig)
                        {
                            _pill.VolSig = volState;
                            if (volState == 0)
                            {
                                SetOpacity(_pill.VolIcon, 0.35);
                            }
                            else
                            {
                                var vg = Icons.Geo(volState == 2 ? Icons.VolumeOff : Icons.Volume);
                                if (!ReferenceEquals(_pill.VolIcon.Data, vg)) _pill.VolIcon.Data = vg;
                                SetFill(_pill.VolIcon, t.TextBrush);
                                SetOpacity(_pill.VolIcon, 0.9);
                            }
                        }
                        SetText(_pill.VolText, volText);
                    }

                    // батарея (значок подсвечивается акцентом, когда питание от сети); опрос раз в 5 с
                    if (_pill.BatText != null && _pill.BatIcon != null && (force || tickNow >= _pillBatNextAt))
                    {
                        _pillBatNextAt = tickNow + 5000;
                        int batState; string batText;
                        if (TrayIndicators.TryGetBattery(out int batPct, out bool charging))
                        {
                            batState = charging ? 1 : 2;
                            batText = $"{batPct}%";
                        }
                        else
                        {
                            batState = 0;
                            batText = "—";
                        }
                        if (batState != _pill.BatSig)
                        {
                            _pill.BatSig = batState;
                            if (batState == 0)
                            {
                                SetFill(_pill.BatIcon, t.TextBrush);
                                SetOpacity(_pill.BatIcon, 0.35);
                            }
                            else
                            {
                                SetFill(_pill.BatIcon, batState == 1 ? t.AccentBrush : t.TextBrush);
                                SetOpacity(_pill.BatIcon, 1.0);
                            }
                        }
                        SetText(_pill.BatText, batText);
                    }
                    break;

                case PillKind.Media:
                    var m = _c.Media.Current;
                    string sig = "media|" + m.TrackKey + "|" + m.ArtKey;
                    if (sig != _pillSig) { RebuildPill(); return; }
                    SetText(_pill.MediaTitle, string.IsNullOrWhiteSpace(m.Title) ? "Без названия" : m.Title);
                    SetText(_pill.MediaSub, MediaSubLine(m));
                    if (_pill.Eq != null && _pill.Eq.Active != m.IsPlaying) _pill.Eq.Active = m.IsPlaying;
                    double pos = m.Position.TotalSeconds + (m.IsPlaying ? (now - m.SampledAt).TotalSeconds : 0);
                    if (pos < 0) pos = 0;
                    double dur = m.Duration.TotalSeconds;
                    if (dur > 0 && pos > dur) pos = dur;
                    if (_pill.MediaTime != null)
                    {
                        string curText = FormatClock(pos);
                        if (_pill.MediaTimeCur != null && !string.Equals(_pill.MediaTimeCur.Text, curText, StringComparison.Ordinal))
                            _pill.MediaTimeCur.Text = curText;
                        string durText = dur > 0 ? " / " + FormatClock(dur) : "";
                        if (_pill.MediaTimeDur != null && !string.Equals(_pill.MediaTimeDur.Text, durText, StringComparison.Ordinal))
                            _pill.MediaTimeDur.Text = durText;
                    }
                    _pillProgress?.SetValue(dur > 0 ? Math.Clamp(pos / dur, 0, 1) : 0);
                    break;

                case PillKind.Alert:
                    var a = _c.CurrentAlert;
                    if (a == null) { UpdatePillKind(); return; }
                    string asig = "alert|" + a.Id + "|" + a.Title + "|" + a.Body;
                    if (asig != _pillSig) { RebuildPill(); return; }
                    SetText(_pill.AlTime, a.Time.ToString("HH:mm"));
                    break;

                case PillKind.Timer:
                    double rem = _c.Timers.TimerRemainingMs;
                    double secs = Math.Ceiling(Math.Max(0, rem) / 1000.0);
                    SetText(_pill.TimerBig, TimerService.FormatMs(secs * 1000.0));
                    SetText(_pill.TimerSmall, _c.Timers.TimerRunning ? "Таймер" : "Таймер · пауза");
                    break;

                case PillKind.Stopwatch:
                    SetText(_pill.SwBig, TimerService.FormatStopwatch(_c.Timers.StopwatchElapsedMs));
                    SetText(_pill.SwSmall, _c.Timers.StopwatchRunning ? "Секундомер" : "Секундомер · пауза");
                    break;

                case PillKind.Game:
                    var s = _c.Stats.Current;
                    SetText(_pill.GmGpu, s.HasGpu ? (s.GpuTemp > 0.5 ? $"{s.GpuUtil:0}% · {s.GpuTemp:0}°" : $"{s.GpuUtil:0}%") : "—");
                    SetText(_pill.GmCpu, $"{s.Cpu:0}%");
                    SetText(_pill.GmRam, $"{s.RamPercent:0}%");
                    SetText(_pill.GmPing, s.PingMs >= 0 ? $"{s.PingMs} мс" : "— мс");
                    SetText(_pill.GmClock, now.ToString("HH:mm"));
                    break;
            }
        }
        catch (Exception ex) { Log.Error("Динамика пилюли", ex); }
    }
}
