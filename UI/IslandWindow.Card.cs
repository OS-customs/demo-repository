using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using TopIsland.Services;

namespace TopIsland.UI;

public sealed partial class IslandWindow
{
    private enum TabId { Home = 0, Stats = 1, Timer = 2, Notes = 3, Design = 4, Control = 5 }

    private sealed class CardDyn
    {
        // Home
        public TextBlock? HomeClock, HomeDate, HomeWeatherTemp, HomeWeatherDesc, HomePlayerTitle, HomePlayerSub;
        public WeatherGlyph? HomeWeatherGlyph;
        public ProgressBarLite? HomeProgress;
        public TextBlock? HomePos, HomeDur;
        public TextBlock? RingCpuVal, RingGpuVal, RingRamVal, RingBatVal;
        public Ring? RingCpu, RingGpu, RingRam, RingBat;
        // Stats
        public TextBlock? StCpu, StCpuLine, StGpu, StGpuLine, StRam, StRamLine, StDisk, StDiskLine, StBat, StBatLine, StPing, StUptime;
        public ProgressBarLite? StCpuBar, StGpuBar, StRamBar, StDiskBar, StBatBar;
        // Timer
        public TextBlock? TimerBig, TimerHint, TimerStartLabel, SwBig, SwHint, SwStartLabel;
        public ProgressBarLite? TimerBar;
        public StackPanel? LapsPanel;
        // Notes
        public TextBox? NoteBox;
        public StackPanel? NotesList;
        // Design
        public TextBlock? OpacityValue, ScaleValue;
        // Control
        public TextBlock? VolValue, BrightValue, LockLabel, AudioHint, BrightHint, PowerSub, BrightSub;
        public TextBlock? AudioOutName, AudioInName, AudioOutSub, AudioInSub;
        public MiniSlider? VolSlider, BrightSlider;
        public Border? MuteBox, BrightPanel, AudioPanel;
        public Path? MuteIcon;
        public ToggleSwitch? DndToggle;
        // Control — сводка MECHREVO
        public TextBlock? CcuSummaryMode, CcuSummarySub;
        // Home — прямой выбор режима MECHREVO
        public TextBlock? HomePerfStatus, HomePerfConn, HomePerfSub;
        // Control — дашборд MECHREVO
        public RadarChart? VenRadar;
        public Ellipse? VenConnDot;
        public TextBlock? VenConn, VenModeBig, VenModeSub, VenTempCpu, VenTempGpu;
        public TextBlock? VenCpuVal, VenCpuSub, VenGpuVal, VenGpuSub, VenRamVal, VenRamSub;
        public ProgressBarLite? VenCpuBar, VenGpuBar, VenRamBar;
        public TextBlock? VenFanCpu, VenFanGpu, VenFanCpuSub, VenFanGpuSub;
        public ToggleSwitch? VenBoostToggle;
        public TextBlock? VenBoostHint;
        public readonly System.Collections.Generic.List<VenDiskRow> VenDisks = new();
        public TextBlock? VenHwCpu, VenHwGpu, VenHwMem, VenHwBios, VenHwEc, VenHwModel;
    }

    private sealed class VenDiskRow
    {
        public string Root = "";
        public TextBlock Name = null!, Value = null!;
        public ProgressBarLite? Bar;
    }

    private CardDyn _dyn = new();
    private readonly System.Collections.Generic.List<Border> _tabButtons = new();
    private readonly System.Collections.Generic.List<Path> _tabIcons = new();
    private readonly System.Collections.Generic.List<Border> _tabGlow = new();
    private Border _pinBtn = null!;
    private Path _pinIcon = null!;
    private Border _collapseBtn = null!;
    private Border _logoBox = null!;

    private static readonly string[] TabIconData = { Icons.Home, Icons.Chart, Icons.Timer, Icons.Note, Icons.Palette, Icons.Tune };

    // Полупрозрачные кисти кэшируются по ARGB: один и тот же экземпляр для одного цвета,
    // поэтому SetBg/SetFill/SetBorder/SetFg корректно пропускают неизменённые значения и не создают мусор.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, SolidColorBrush> AlphaBrushCache = new();
    private static Brush A(Color c, double alpha)
    {
        var col = ThemeRuntime.WithAlpha(c, alpha);
        uint key = ((uint)col.A << 24) | ((uint)col.R << 16) | ((uint)col.G << 8) | col.B;
        return AlphaBrushCache.GetOrAdd(key, k =>
        {
            var b = new SolidColorBrush(Color.FromArgb((byte)(k >> 24), (byte)(k >> 16), (byte)(k >> 8), (byte)k));
            b.Freeze();
            return b;
        });
    }

    private Grid BuildHeader()
    {
        var t = T;
        var g = new Grid { Height = 40 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _logoBox = new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(8),
            Background = t.AccentBrush,
            Child = new Ellipse { Width = 9, Height = 9, Fill = t.OnAccentBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var title = Ui.Text("Top Island", 13.5, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        title.Margin = new Thickness(9, 0, 0, 0);
        left.Children.Add(_logoBox);
        left.Children.Add(title);
        Grid.SetColumn(left, 0);
        g.Children.Add(left);

        _tabBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < TabIconData.Length; i++)
        {
            int idx = i;
            var icon = Icons.Make(TabIconData[i], 19, t.SubBrush);
            var b = new Border
            {
                Width = 33, Height = 34, CornerRadius = new CornerRadius(11),
                Background = Brushes.Transparent, Child = icon, Cursor = Cursors.Hand,
                Margin = new Thickness(1.5, 0, 1.5, 0), RenderTransformOrigin = new Point(0.5, 0.5),
                BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent,
            };
            b.MouseLeftButtonDown += (_, e) => { b.RenderTransform = new ScaleTransform(0.92, 0.92); e.Handled = true; };
            b.MouseLeftButtonUp += (_, e) => { b.RenderTransform = Transform.Identity; if (b.IsMouseOver) SetTab(idx); e.Handled = true; };
            b.MouseEnter += (_, _) => { if (!IsTabActive(idx)) { b.Background = T.InnerBrush; } };
            b.MouseLeave += (_, _) => { b.RenderTransform = Transform.Identity; StyleTabButton(idx); };
            _tabButtons.Add(b);
            _tabIcons.Add(icon);
            _tabBar.Children.Add(b);
        }
        Grid.SetColumn(_tabBar, 1);
        g.Children.Add(_tabBar);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        _pinBtn = MakeHeaderButton(Icons.Pin, out _pinIcon, TogglePin, 4);
        _collapseBtn = MakeHeaderButton(Icons.Close, out _, () => Collapse(dismissAlert: true), 0);
        right.Children.Add(_pinBtn);
        right.Children.Add(_collapseBtn);
        Grid.SetColumn(right, 2);
        g.Children.Add(right);

        return g;
    }

    private Border MakeHeaderButton(string iconData, out Path icon, Action onClick, double rightMargin)
    {
        var t = T;
        icon = Icons.Make(iconData, 17, t.SubBrush);
        var b = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(10), Background = Brushes.Transparent,
            Child = icon, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, rightMargin, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        b.MouseEnter += (_, _) => { if (b.Background == Brushes.Transparent) b.Background = t.InnerBrush; };
        b.MouseLeave += (_, _) => { b.RenderTransform = Transform.Identity; UpdateHeader(); };
        b.MouseLeftButtonDown += (_, e) => { b.RenderTransform = new ScaleTransform(0.92, 0.92); e.Handled = true; };
        b.MouseLeftButtonUp += (_, e) =>
        {
            b.RenderTransform = Transform.Identity;
            if (b.IsMouseOver) onClick();
            e.Handled = true;
        };
        return b;
    }

    private bool IsTabActive(int idx) => _alertViewItem == null && _tab == idx;

    private void TemplateTabButton(Border b, Path icon, int idx)
    {
        var t = T;
        if (IsTabActive(idx))
        {
            b.Background = A(t.Accent, 0.17);
            b.BorderBrush = A(t.Accent, 0.30);
            icon.Fill = t.AccentBrush;
        }
        else
        {
            b.Background = Brushes.Transparent;
            b.BorderBrush = Brushes.Transparent;
            icon.Fill = t.SubBrush;
        }
    }

    private void StyleTabButton(int idx) => TemplateTabButton(_tabButtons[idx], _tabIcons[idx], idx);

    private void UpdateHeader()
    {
        try
        {
            var t = T;
            for (int i = 0; i < _tabButtons.Count; i++) StyleTabButton(i);
            _pinBtn.Background = _pinned ? A(t.Accent, 0.20) : Brushes.Transparent;
            _pinIcon.Fill = _pinned ? t.AccentBrush : t.SubBrush;
            _collapseBtn.Background = Brushes.Transparent;
            _logoBox.Background = t.AccentBrush;
            (_logoBox.Child as Ellipse)!.Fill = t.OnAccentBrush;
        }
        catch { }
    }

    private void RefreshCardBody(bool force = false)
    {
        try
        {
            EndNoteBoxRef();
            _body.Children.Clear();
            _dyn = new CardDyn();
            _notesSig = "";
            _noteDueLabels.Clear();
            _wifiBuilding = false;
            _btBuilding = false;
            EndTypingIfNoInput();
            if (_alertViewItem != null)
            {
                _body.Children.Add(BuildAlertCardView(_alertViewItem));
            }
            else
            {
                switch (_tab)
                {
                    case (int)TabId.Stats: _body.Children.Add(BuildStatsTab()); break;
                    case (int)TabId.Timer: _body.Children.Add(BuildTimerTab()); break;
                    case (int)TabId.Notes: _body.Children.Add(BuildNotesTab()); break;
                    case (int)TabId.Design: _body.Children.Add(BuildDesignTab()); break;
                    case (int)TabId.Control: _body.Children.Add(BuildControlTab()); break;
                    default: _body.Children.Add(BuildHomeTab()); break;
                }
            }
            _measureCard = true;
            UpdateHeader();
            if (_expanded) MeasureCardNow();
            UpdateCardDynamic();
            // Сообщаем контроллеру, что изменилась видимая вкладка/режим: включает/выключает опрос Wi‑Fi, BT, CCU, быстрый опрос центра управления.
            _c.NotifyIslandUiChanged();
        }
        catch (Exception ex) { Log.Error("Карточка: построение", ex); }
    }

    // ---------------- small building blocks ----------------

    private Border Chip(string text, Brush bg, Brush fg, double size = 10.5, double padX = 9, double padY = 4)
    {
        return new Border
        {
            Background = bg,
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(padX, padY, padX, padY),
            VerticalAlignment = VerticalAlignment.Center,
            Child = Ui.Text(text, size, fg, FontWeights.SemiBold),
            IsHitTestVisible = false,
        };
    }

    private Grid SectionTitle(string text, string? right = null, Action<TextBlock>? captureRight = null)
    {
        var t = T;
        var g = new Grid { Margin = new Thickness(2, 0, 2, 8) };
        var left = Ui.Text(text.ToUpperInvariant(), 10.5, t.SubBrush, FontWeights.SemiBold, Ui.TextFont, 0.9);
        g.Children.Add(left);
        if (right != null)
        {
            var r = Ui.Text(right, 10.5, t.SubBrush, FontWeights.Medium, opacity: 0.85);
            r.HorizontalAlignment = HorizontalAlignment.Right;
            g.Children.Add(r);
            captureRight?.Invoke(r);
        }
        return g;
    }

    private Border Panel(UIElement? child, double radius = 18, Thickness? padding = null, Brush? bg = null, Brush? border = null, double borderThickness = 1)
    {
        var t = T;
        return new Border
        {
            Background = bg ?? t.InnerBrush,
            BorderBrush = border ?? t.BorderBrush,
            BorderThickness = new Thickness(border != null ? borderThickness : 1),
            CornerRadius = new CornerRadius(radius),
            Padding = padding ?? new Thickness(14),
            Child = child,
            SnapsToDevicePixels = true,
        };
    }

    private Border ActionButton(string text, bool primary, Action onClick, double minWidth = 0)
    {
        var t = T;
        Brush normal = primary ? t.AccentBrush : t.InnerBrush;
        Brush hover = primary ? t.Brush(ThemeRuntime.Mix(t.Accent, Colors.White, 0.14)) : t.TrackBrush;
        var tb = Ui.Text(text, 12.5, primary ? t.OnAccentBrush : t.TextBrush, FontWeights.SemiBold);
        tb.TextAlignment = TextAlignment.Center;
        var b = Ui.Pressable(tb, onClick, normal, hover, 12, new Thickness(16, 10, 16, 10), primary ? null : t.BorderBrush, 1);
        if (minWidth > 0) b.MinWidth = minWidth;
        return b;
    }

    private Border IconActionButton(string iconData, string label, Action onClick)
    {
        var t = T;
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var ic = Icons.Make(iconData, 15, t.TextBrush);
        ic.Margin = new Thickness(0, 0, 6, 0);
        sp.Children.Add(ic);
        sp.Children.Add(Ui.Text(label, 12, t.TextBrush, FontWeights.SemiBold));
        return Ui.Pressable(sp, onClick, t.InnerBrush, t.TrackBrush, 11, new Thickness(10, 9, 12, 9), t.BorderBrush, 1);
    }

    private void CopyToClipboard(string? text, Action? done = null)
    {
        if (string.IsNullOrEmpty(text)) return;
        for (int i = 0; i < 3; i++)
        {
            try
            {
                System.Windows.Clipboard.SetText(text);
                _c.Clipboard.MarkOwnCopy(text);
                done?.Invoke();
                return;
            }
            catch
            {
                try { System.Threading.Thread.Sleep(25); } catch { }
            }
        }
    }

    // ---------------- alert card ----------------

    private FrameworkElement BuildAlertCardView(AlertItem a)
    {
        var t = T;
        var root = new StackPanel { Orientation = Orientation.Vertical };
        bool isTranslation = a.Kind == AlertKind.ClipboardTranslation;
        string eyebrow = !string.IsNullOrWhiteSpace(a.Eyebrow) ? a.Eyebrow : (isTranslation ? "Перевод" : "Уведомление");
        string lang = TranslationService.LangUpper(a.SourceLang);
        if (lang.Length == 0) lang = "EN";

        // ---- header ----
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Color col = Color.FromArgb((byte)(a.AvatarColor >> 24), (byte)(a.AvatarColor >> 16), (byte)(a.AvatarColor >> 8), (byte)a.AvatarColor);
        FrameworkElement av;
        if (isTranslation)
        {
            av = Ui.Round(A(t.Accent, 0.16), 15, Icons.Make(Icons.Translate, 22, t.AccentBrush));
        }
        else if (a.Kind == AlertKind.ReminderDue)
        {
            av = Ui.Round(A(t.Accent, 0.16), 15, Icons.Make(Icons.Bell, 22, t.AccentBrush));
        }
        else if (a.Kind == AlertKind.TimerDone)
        {
            av = Ui.Round(A(t.Accent, 0.16), 15, Icons.Make(Icons.Timer, 22, t.AccentBrush));
        }
        else
        {
            av = Ui.CircleAvatar(a.Avatar, string.IsNullOrEmpty(a.AvatarLetter) ? "У" : a.AvatarLetter, col, 46);
        }
        av.Width = 46; av.Height = 46;
        av.VerticalAlignment = VerticalAlignment.Top;
        av.Margin = new Thickness(0, 0, 12, 0);
        Grid.SetColumn(av, 0);
        head.Children.Add(av);

        var hs = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        var eyebrowRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        eyebrowRow.Children.Add(Ui.Text(eyebrow, 11.5, t.AccentBrush, FontWeights.SemiBold));
        var time = Ui.Text(a.Time.ToString("HH:mm"), 11, t.SubBrush, FontWeights.Medium);
        time.Margin = new Thickness(8, 0, 0, 0);
        eyebrowRow.Children.Add(time);
        hs.Children.Add(eyebrowRow);

        string titleText = isTranslation
            ? (string.IsNullOrWhiteSpace(a.Provider) ? "Перевод на русский" : "Перевод на русский · " + a.Provider)
            : (string.IsNullOrWhiteSpace(a.Title) ? "Уведомление" : a.Title);
        var title = Ui.Text(titleText, isTranslation ? 16 : 17, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: isTranslation ? 22 : 23);
        title.Margin = new Thickness(0, 3, 0, 0);
        hs.Children.Add(title);
        Grid.SetColumn(hs, 1);
        head.Children.Add(hs);
        root.Children.Add(head);

        string translated = !string.IsNullOrWhiteSpace(a.TranslatedText) ? a.TranslatedText! : (a.TranslatedBody ?? "");
        string original = isTranslation ? (a.Body ?? "") : (a.Body ?? "");
        bool hasTranslation = !string.IsNullOrWhiteSpace(translated);
        bool pending = a.TranslationPending;
        string? translatedTitle = a.TranslatedTitle;

        if (isTranslation)
        {
            // ---- translated text (main) ----
            var trText = Ui.Text(hasTranslation ? translated : (pending ? "Перевод…" : a.TranslatedText ?? "…"), 16.5, hasTranslation ? t.TextBrush : t.SubBrush, FontWeights.Medium, Ui.TextFont, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 24);
            root.Children.Add(Spacer(14));
            root.Children.Add(Panel(trText, 18, new Thickness(16, 14, 16, 14), A(t.Accent, 0.10), A(t.Accent, 0.35), 1));

            // ---- original ----
            if (!string.IsNullOrWhiteSpace(original))
            {
                var origLabel = Ui.Text($"ОРИГИНАЛ · {lang}", 10, t.SubBrush, FontWeights.SemiBold, opacity: 0.9);
                var orig = Ui.Text(original, 12.5, t.SubBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 18);
                orig.Margin = new Thickness(0, 5, 0, 0);
                var origStack = new StackPanel { Orientation = Orientation.Vertical };
                origStack.Children.Add(origLabel);
                origStack.Children.Add(orig);
                root.Children.Add(Spacer(10));
                root.Children.Add(Panel(origStack, 16, new Thickness(14, 11, 14, 12)));
            }
        }
        else
        {
            // ---- notification / timer / reminder ----
            if (!string.IsNullOrWhiteSpace(translatedTitle))
            {
                var tt = Ui.Text(translatedTitle!, 15, t.AccentBrush, FontWeights.SemiBold, Ui.DisplayFont, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 21);
                tt.Margin = new Thickness(2, 12, 2, 0);
                root.Children.Add(tt);
            }

            string bodyText = original;
            if (!string.IsNullOrWhiteSpace(original))
            {
                var origLabel = Ui.Text(hasTranslation ? $"ОРИГИНАЛ · {lang}" : "", 10, t.SubBrush, FontWeights.SemiBold, opacity: 0.9);
                origLabel.Visibility = hasTranslation ? Visibility.Visible : Visibility.Collapsed;
                var orig = Ui.Text(bodyText, hasTranslation ? 13 : 14, hasTranslation ? t.SubBrush : t.TextBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: hasTranslation ? 19 : 21);
                orig.Margin = new Thickness(0, hasTranslation ? 5 : 0, 0, 0);
                var st = new StackPanel { Orientation = Orientation.Vertical };
                st.Children.Add(origLabel);
                st.Children.Add(orig);
                root.Children.Add(Spacer(14));
                root.Children.Add(Panel(st, 18, new Thickness(15, 12, 15, 13), A(t.Accent, 0.07), A(t.Accent, 0.28), 1));
            }

            if (hasTranslation)
            {
                var trLabel = Ui.Text($"ПЕРЕВОД · RU" + (string.IsNullOrWhiteSpace(a.Provider) ? "" : " · " + a.Provider), 10, t.AccentBrush, FontWeights.SemiBold);
                var tr = Ui.Text(translated, 14.5, t.TextBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 21);
                tr.Margin = new Thickness(0, 5, 0, 0);
                var st = new StackPanel { Orientation = Orientation.Vertical };
                st.Children.Add(trLabel);
                st.Children.Add(tr);
                root.Children.Add(Spacer(10));
                root.Children.Add(Panel(st, 16, new Thickness(14, 10, 14, 12), A(t.Accent, 0.10), A(t.Accent, 0.30), 1));
            }
            else if (pending)
            {
                var pend = Ui.Text("Перевод…", 12.5, t.AccentBrush, FontWeights.Medium);
                pend.Margin = new Thickness(2, 10, 0, 0);
                root.Children.Add(pend);
            }
        }

        // ---- buttons ----
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Margin = new Thickness(0, 18, 0, 0);

        string copyText = isTranslation ? (hasTranslation ? translated : original) : (!string.IsNullOrWhiteSpace(translated) ? translated : (translatedTitle ?? original));
        if (!string.IsNullOrWhiteSpace(copyText))
        {
            Border? copyBtn = null;
            var copyLabel = Ui.Text("Копировать", 12.5, t.TextBrush, FontWeights.SemiBold);
            copyLabel.TextAlignment = TextAlignment.Center;
            Brush normalBg = t.InnerBrush;
            copyBtn = Ui.Pressable(copyLabel, () =>
            {
                CopyToClipboard(copyText, () => copyLabel.Text = "Скопировано ✓");
            }, normalBg, t.TrackBrush, 12, new Thickness(16, 10, 16, 10), t.BorderBrush, 1);
            buttons.Children.Add(copyBtn);
        }

        if (!isTranslation && !string.IsNullOrWhiteSpace(a.ReminderId))
        {
            string rid = a.ReminderId!;
            var doneBtn = ActionButton("Готово", false, () =>
            {
                _c.Timers.ToggleDone(rid);
                Collapse(dismissAlert: true);
            });
            doneBtn.Margin = new Thickness(8, 0, 0, 0);
            buttons.Children.Add(doneBtn);
        }

        var close = ActionButton("Закрыть", true, () => Collapse(dismissAlert: true), 104);
        close.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(close);
        root.Children.Add(buttons);

        return root;
    }

    private static FrameworkElement Spacer(double h) => new Border { Height = h, Background = Brushes.Transparent, IsHitTestVisible = false };

    // ---------------- dynamic card updates ----------------

    private void UpdateCardDynamic()
    {
        try
        {
            if (!_expanded || _alertViewItem != null) return;
            var now = DateTime.Now;
            switch (_tab)
            {
                case (int)TabId.Home: UpdateHomeDynamic(now); break;
                case (int)TabId.Stats: UpdateStatsDynamic(); break;
                case (int)TabId.Timer: UpdateTimerDynamic(); break;
                case (int)TabId.Control:
                    if (_ctrlWifiOpen) UpdateWifiDynamic();
                    else if (_ctrlBtOpen) UpdateBtDynamic();
                    else if (_ctrlAudioOpen) UpdateAudioDynamic();
                    break;
            }
        }
        catch (Exception ex) { Log.Error("Динамика карточки", ex); }
    }
}
