using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TopIsland.Services;

namespace TopIsland.UI;

public sealed partial class IslandWindow
{
    private TextBox? _noteBox;
    private readonly List<Border> _noteChips = new();
    private readonly List<TextBlock> _noteChipLabels = new();
    private TextBlock? _noteHintText;
    private TextBlock? _noteAddLabel;
    private Border? _noteCancelBtn;
    private int _noteDueIndex;
    private string _noteDraft = "";
    private bool _notesDirty;
    private string _editingNoteId = "";
    private string _notesSig = "";
    private sealed class NoteDueRef
    {
        public ReminderItem Item = null!;
        public TextBlock Label = null!;
        public string Sig = "";
    }
    private readonly Dictionary<string, NoteDueRef> _noteDueLabels = new();
    private MiniSlider? _opacitySlider;
    private MiniSlider? _scaleSlider;
    private int _lapsShownN = -1;

    // В обычном режиме 7 чипов срока, в режиме редактирования — 8 (первые два: «Срок не менять» / «Убрать срок»).
    private static readonly string[] NoteAddChipLabels = { "Без напоминания", "10 мин", "30 мин", "1 ч", "3 ч", "завтра", "1 день" };
    private static readonly string[] NoteEditChipLabels = { "Срок не менять", "Убрать срок", "10 мин", "30 мин", "1 ч", "3 ч", "завтра", "1 день" };

    // ================= TIMER TAB =================

    private Border SmallChip(string text, Action onClick, bool active = false)
    {
        var t = T;
        Brush normal = active ? A(t.Accent, 0.18) : t.InnerBrush;
        Brush hover = active ? A(t.Accent, 0.26) : t.TrackBrush;
        var tb = Ui.Text(text, 11.5, active ? t.AccentBrush : t.TextBrush, FontWeights.SemiBold);
        tb.TextAlignment = TextAlignment.Center;
        return Ui.Pressable(tb, onClick, normal, hover, 10, new Thickness(10, 7, 10, 7), t.BorderBrush, 1);
    }

    private FrameworkElement BuildTimerTab()
    {
        var t = T;
        var root = new StackPanel { Orientation = Orientation.Vertical };

        // ---------- timer ----------
        root.Children.Add(SectionTitle("Таймер", "обратный отсчёт"));
        var tp = new StackPanel { Orientation = Orientation.Vertical };
        _dyn.TimerBig = Ui.Text("05:00", 38, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        _dyn.TimerBig.HorizontalAlignment = HorizontalAlignment.Center;
        tp.Children.Add(_dyn.TimerBig);
        _dyn.TimerHint = Ui.Text("", 11.5, t.SubBrush, FontWeights.Medium);
        _dyn.TimerHint.HorizontalAlignment = HorizontalAlignment.Center;
        _dyn.TimerHint.Margin = new Thickness(0, 2, 0, 0);
        tp.Children.Add(_dyn.TimerHint);
        _dyn.TimerBar = new ProgressBarLite { Height = 5, BarHeight = 5, Margin = new Thickness(4, 14, 4, 0) };
        _dyn.TimerBar.SetBrushes(t.TrackBrush, t.AccentBrush);
        tp.Children.Add(_dyn.TimerBar);

        var ctr = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        var minus = SmallChip("−1 мин", () => TimerAdjust(-1));
        var startLabel = Ui.Text("Старт", 13, t.OnAccentBrush, FontWeights.SemiBold);
        startLabel.TextAlignment = TextAlignment.Center;
        _dyn.TimerStartLabel = startLabel;
        var start = Ui.Pressable(startLabel, TimerStartPause, t.AccentBrush, t.Brush(ThemeRuntime.Mix(t.Accent, Colors.White, 0.14)), 12, new Thickness(26, 9, 26, 9));
        start.Margin = new Thickness(8, 0, 8, 0);
        var plus = SmallChip("+1 мин", () => TimerAdjust(1));
        var reset = SmallChip("Сброс", TimerReset);
        reset.Margin = new Thickness(8, 0, 0, 0);
        ctr.Children.Add(minus); ctr.Children.Add(start); ctr.Children.Add(plus); ctr.Children.Add(reset);
        tp.Children.Add(ctr);

        var presets = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        foreach (int mins in new[] { 1, 3, 5, 10, 25 })
        {
            int m = mins;
            var c = SmallChip(m + " мин", () => TimerPreset(m), Math.Abs(_c.Timers.TimerDurationMs - m * 60000.0) < 500 && !_c.Timers.TimerRunning);
            c.Margin = new Thickness(3, 0, 3, 0);
            presets.Children.Add(c);
        }
        tp.Children.Add(presets);
        root.Children.Add(Panel(tp, 18, new Thickness(14, 14, 14, 14)));

        // ---------- stopwatch ----------
        root.Children.Add(Spacer(12));
        root.Children.Add(SectionTitle("Секундомер", "точность 0,1 с"));
        var sp = new StackPanel { Orientation = Orientation.Vertical };
        _dyn.SwBig = Ui.Text("00:00.0", 38, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
        _dyn.SwBig.HorizontalAlignment = HorizontalAlignment.Center;
        sp.Children.Add(_dyn.SwBig);
        _dyn.SwHint = Ui.Text("", 11.5, t.SubBrush, FontWeights.Medium);
        _dyn.SwHint.HorizontalAlignment = HorizontalAlignment.Center;
        _dyn.SwHint.Margin = new Thickness(0, 2, 0, 0);
        sp.Children.Add(_dyn.SwHint);

        var sctr = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        var swLabel = Ui.Text("Старт", 13, t.OnAccentBrush, FontWeights.SemiBold);
        swLabel.TextAlignment = TextAlignment.Center;
        _dyn.SwStartLabel = swLabel;
        var swStart = Ui.Pressable(swLabel, () => { _c.Timers.StopwatchToggle(); }, t.AccentBrush, t.Brush(ThemeRuntime.Mix(t.Accent, Colors.White, 0.14)), 12, new Thickness(26, 9, 26, 9));
        var lap = SmallChip("Круг", () => { if (_c.Timers.StopwatchElapsedMs > 1) _c.Timers.StopwatchLap(); });
        lap.Margin = new Thickness(8, 0, 0, 0);
        var swReset = SmallChip("Сброс", () => { _c.Timers.StopwatchReset(); });
        swReset.Margin = new Thickness(8, 0, 0, 0);
        sctr.Children.Add(swStart); sctr.Children.Add(lap); sctr.Children.Add(swReset);
        sp.Children.Add(sctr);

        _dyn.LapsPanel = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 10, 0, 0) };
        _lapsShownN = -1;
        sp.Children.Add(_dyn.LapsPanel);
        root.Children.Add(Panel(sp, 18, new Thickness(14, 14, 14, 14)));

        return root;
    }

    private void TimerAdjust(int deltaMinutes)
    {
        if (_c.Timers.TimerRunning) return;
        _timerEngaged = false;
        _c.Timers.AdjustTimerMinutes(deltaMinutes);
        _timerEngaged = false;
    }

    private void TimerPreset(int minutes)
    {
        if (_c.Timers.TimerRunning) return;
        // Снимаем «занятость» таймера до изменения длительности: StateChanged внутри SetTimerMinutes
        // должен сразу убрать пилюлю таймера, а не оставлять старое значение.
        _timerEngaged = false;
        _c.Timers.SetTimerMinutes(minutes);
        _timerEngaged = false;
    }

    private void TimerStartPause()
    {
        if (_c.Timers.TimerRunning)
        {
            _c.Timers.TimerPause();
            return;
        }
        if (_c.Timers.TimerRemainingMs <= 10 || _c.Timers.TimerRemainingMs < 0)
        {
            // повтор после завершения
            _c.Timers.TimerReset();
        }
        _timerEngaged = true;
        _c.Timers.TimerStart();
        if (!_c.Timers.TimerRunning) _timerEngaged = false;
    }

    private void TimerReset()
    {
        _timerEngaged = false;
        _c.Timers.TimerReset();
    }

    private void UpdateTimerDynamic()
    {
        var tm = _c.Timers;
        if (_dyn.TimerBig != null)
        {
            double rem = tm.TimerRemainingMs;
            double secs = Math.Ceiling(Math.Max(0, rem) / 1000.0);
            SetText(_dyn.TimerBig, TimerService.FormatMs(secs * 1000.0));
            _dyn.TimerBar?.SetValue(tm.TimerProgress);
            if (_dyn.TimerHint != null)
            {
                if (tm.TimerRunning)
                {
                    var end = DateTime.Now.AddMilliseconds(rem);
                    SetText(_dyn.TimerHint, $"Идёт отсчёт · сигнал в {end:HH:mm}" + (end.Date != DateTime.Today ? " (завтра)" : ""));
                }
                else if (rem <= 10)
                {
                    SetText(_dyn.TimerHint, "Таймер завершён — нажмите «Старт», чтобы повторить");
                }
                else
                {
                    bool paused = rem < tm.TimerDurationMs - 500;
                    SetText(_dyn.TimerHint, (paused ? "Пауза · осталось " : "Длительность · ") + TimerService.FormatDurationLabel(rem));
                }
            }
            SetText(_dyn.TimerStartLabel, tm.TimerRunning ? "Пауза" : (tm.TimerRemainingMs <= 10 ? "Снова" : (tm.TimerRemainingMs < tm.TimerDurationMs - 500 ? "Продолжить" : "Старт")));
        }

        if (_dyn.SwBig != null)
        {
            SetText(_dyn.SwBig, TimerService.FormatStopwatch(tm.StopwatchElapsedMs));
            if (_dyn.SwHint != null)
            {
                int n = tm.Laps.Count;
                SetText(_dyn.SwHint, tm.StopwatchRunning ? (n > 0 ? $"Идёт · кругов: {n}" : "Идёт отсчёт") : (tm.StopwatchElapsedMs > 1 ? "Пауза" : "Готов к запуску"));
            }
            SetText(_dyn.SwStartLabel, tm.StopwatchRunning ? "Пауза" : (tm.StopwatchElapsedMs > 1 ? "Продолжить" : "Старт"));
            if (_dyn.LapsPanel != null)
            {
                int n = tm.Laps.Count;
                if (n == 0)
                {
                    if (_dyn.LapsPanel.Children.Count > 0) _dyn.LapsPanel.Children.Clear();
                    _lapsShownN = 0;
                }
                else if (_lapsShownN != n)
                {
                    // Пересобираем список при каждом новом круге, даже если на экране
                    // по-прежнему 5 строк: раньше 6-й и следующие круги не обновляли текст.
                    // Laps[0] — самый свежий круг (номер n), Laps[n-1] — первый.
                    _lapsShownN = n;
                    int show = Math.Min(n, 5);
                    _dyn.LapsPanel.Children.Clear();
                    var t = T;
                    for (int i = 0; i < show; i++)
                    {
                        double ms = tm.Laps[i];
                        var row = new Grid { Margin = new Thickness(2, 0, 2, i == show - 1 ? 0 : 4) };
                        var l = Ui.Text($"Круг {n - i}", 11.5, t.SubBrush, FontWeights.Medium);
                        l.VerticalAlignment = VerticalAlignment.Center;
                        var v = Ui.Text(TimerService.FormatStopwatch(ms), 11.5, t.TextBrush, FontWeights.SemiBold, Ui.DisplayFont);
                        v.HorizontalAlignment = HorizontalAlignment.Right;
                        v.VerticalAlignment = VerticalAlignment.Center;
                        row.Children.Add(l);
                        row.Children.Add(v);
                        _dyn.LapsPanel.Children.Add(row);
                    }
                    _measureCard = true;
                }
            }
        }
    }

    // ================= NOTES TAB =================

    private FrameworkElement BuildNotesTab()
    {
        var t = T;
        var root = new StackPanel { Orientation = Orientation.Vertical };

        root.Children.Add(SectionTitle("Заметки и напоминания", "хранятся локально"));

        // input
        var inputPanel = Panel(null, 16, new Thickness(10, 10, 10, 12));
        var ip = new StackPanel { Orientation = Orientation.Vertical };

        var boxGrid = new Grid();
        var tb = new TextBox
        {
            Background = Brushes.Transparent,
            Foreground = t.TextBrush,
            CaretBrush = t.AccentBrush,
            SelectionBrush = t.AccentBrush,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4, 5, 4, 5),
            FontSize = 13.5,
            FontFamily = Ui.TextFont,
            AcceptsReturn = false,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 34,
            MaxHeight = 76,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            FocusVisualStyle = null,
            Text = _noteDraft,
        };
        var placeholder = Ui.Text("Заметка или напоминание…", 13.5, t.SubBrush, FontWeights.Medium, opacity: 0.75);
        placeholder.HorizontalAlignment = HorizontalAlignment.Left;
        placeholder.Margin = new Thickness(5, 0, 0, 0);
        placeholder.Visibility = string.IsNullOrEmpty(_noteDraft) ? Visibility.Visible : Visibility.Collapsed;
        tb.TextChanged += (_, _) =>
        {
            _noteDraft = tb.Text ?? "";
            placeholder.Visibility = string.IsNullOrEmpty(_noteDraft) ? Visibility.Visible : Visibility.Collapsed;
        };
        tb.PreviewMouseLeftButtonDown += (_, _) => BeginTyping();
        tb.GotKeyboardFocus += (_, _) => BeginTyping();
        tb.LostKeyboardFocus += (_, _) =>
        {
            EndTyping();
            if (_notesDirty && !_typing) { _notesDirty = false; RefreshCardBody(force: true); }
        };
        tb.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { AddNoteFromBox(); e.Handled = true; }
            else if (e.Key == Key.Escape && _editingNoteId.Length > 0) { CancelNoteEdit(); e.Handled = true; }
        };
        boxGrid.Children.Add(tb);
        boxGrid.Children.Add(placeholder);
        ip.Children.Add(boxGrid);
        _noteBox = tb;
        _dyn.NoteBox = tb;

        // due chips (8 слотов: в обычном режиме последний скрыт, в режиме правки первые два меняют смысл)
        var chips = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 9, 0, 0) };
        _noteChips.Clear();
        _noteChipLabels.Clear();
        for (int i = 0; i < 8; i++)
        {
            int idx = i;
            var tb2 = Ui.Text("", 11, t.TextBrush, FontWeights.SemiBold);
            var chip = Ui.Pressable(tb2, () =>
            {
                _noteDueIndex = idx;
                StyleNoteChips();
            }, t.TrackBrush, A(t.Text, 0.10), 9, new Thickness(10, 5, 10, 5), t.BorderBrush, 1);
            chip.Margin = new Thickness(0, 0, 5, 7);
            _noteChips.Add(chip);
            _noteChipLabels.Add(tb2);
            chips.Children.Add(chip);
        }
        ip.Children.Add(chips);

        // add row: hint + cancel + button
        var addRow = new Grid { Margin = new Thickness(2, 0, 0, 0) };
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _noteHintText = Ui.Text("Enter — добавить", 11, t.SubBrush, FontWeights.Medium, opacity: 0.85);
        _noteHintText.VerticalAlignment = VerticalAlignment.Center;
        _noteHintText.TextWrapping = TextWrapping.Wrap;
        addRow.Children.Add(_noteHintText);

        var cancelLabel = Ui.Text("Отмена", 12, t.SubBrush, FontWeights.SemiBold);
        cancelLabel.TextAlignment = TextAlignment.Center;
        _noteCancelBtn = Ui.Pressable(cancelLabel, CancelNoteEdit, t.TrackBrush, A(t.Text, 0.10), 10, new Thickness(12, 8, 12, 8), t.BorderBrush, 1);
        _noteCancelBtn.VerticalAlignment = VerticalAlignment.Center;
        _noteCancelBtn.Margin = new Thickness(6, 0, 0, 0);
        _noteCancelBtn.Visibility = Visibility.Collapsed;
        Grid.SetColumn(_noteCancelBtn, 1);
        addRow.Children.Add(_noteCancelBtn);

        var addLabel = Ui.Text("Добавить", 12.5, t.OnAccentBrush, FontWeights.SemiBold);
        _noteAddLabel = addLabel;
        var addBtn = Ui.Pressable(addLabel, AddNoteFromBox, t.AccentBrush, t.Brush(ThemeRuntime.Mix(t.Accent, Colors.White, 0.14)), 11, new Thickness(18, 8, 18, 8));
        addBtn.VerticalAlignment = VerticalAlignment.Center;
        addBtn.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(addBtn, 2);
        addRow.Children.Add(addBtn);
        ip.Children.Add(addRow);

        inputPanel.Child = ip;
        root.Children.Add(inputPanel);
        UpdateNoteChipLabels();
        StyleNoteChips();

        root.Children.Add(Spacer(12));
        root.Children.Add(SectionTitle("Список", ""));
        _dyn.NotesList = new StackPanel { Orientation = Orientation.Vertical };
        root.Children.Add(_dyn.NotesList);
        UpdateNotesList();
        return root;
    }

    private void StyleNoteChips()
    {
        var t = T;
        for (int i = 0; i < _noteChips.Count; i++)
        {
            bool sel = i == _noteDueIndex;
            var b = _noteChips[i];
            b.Background = sel ? A(t.Accent, 0.20) : t.TrackBrush;
            b.BorderBrush = sel ? A(t.Accent, 0.45) : t.BorderBrush;
            if (b.Child is TextBlock tb) tb.Foreground = sel ? t.AccentBrush : t.SubBrush;
        }
    }

    private void UpdateNoteChipLabels()
    {
        bool edit = _editingNoteId.Length > 0;
        var labels = edit ? NoteEditChipLabels : NoteAddChipLabels;
        for (int i = 0; i < _noteChips.Count; i++)
        {
            bool vis = i < labels.Length;
            _noteChips[i].Visibility = vis ? Visibility.Visible : Visibility.Collapsed;
            if (vis && i < _noteChipLabels.Count) SetText(_noteChipLabels[i], labels[i]);
        }
        SetText(_noteHintText, edit ? "Изменение заметки · Enter — сохранить" : "Enter — добавить");
        SetText(_noteAddLabel, edit ? "Сохранить" : "Добавить");
        if (_noteCancelBtn != null) _noteCancelBtn.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
    }

    private static TimeSpan TomorrowMorningDelay()
    {
        var target = DateTime.Today.AddDays(1).AddHours(9);
        var d = target - DateTime.Now;
        return d > TimeSpan.Zero ? d : TimeSpan.FromHours(12);
    }

    private static TimeSpan? NoteDueFromIndex(int idx) => idx switch
    {
        1 => TimeSpan.FromMinutes(10),
        2 => TimeSpan.FromMinutes(30),
        3 => TimeSpan.FromHours(1),
        4 => TimeSpan.FromHours(3),
        5 => TomorrowMorningDelay(),
        6 => TimeSpan.FromDays(1),
        _ => (TimeSpan?)null,
    };

    private void RemeasureNotesIfVisible()
    {
        if (_expanded && _alertViewItem == null && _tab == 3)
        {
            _measureCard = true;
            MeasureCardNow();
        }
    }

    private void BeginNoteEdit(ReminderItem r)
    {
        _editingNoteId = r.Id;
        _noteDueIndex = 0;
        _noteDraft = r.Text;
        if (_noteBox != null)
        {
            _noteBox.Text = r.Text;
            _noteBox.CaretIndex = _noteBox.Text.Length;
            _noteBox.Focus();
        }
        UpdateNoteChipLabels();
        StyleNoteChips();
        UpdateNotesList();
        RemeasureNotesIfVisible();
    }

    private void ResetNoteEditor(bool clearBox)
    {
        _editingNoteId = "";
        _noteDueIndex = 0;
        _noteDraft = "";
        if (clearBox && _noteBox != null) _noteBox.Text = "";
        UpdateNoteChipLabels();
        StyleNoteChips();
    }

    private void CancelNoteEdit()
    {
        if (_editingNoteId.Length == 0) return;
        ResetNoteEditor(clearBox: true);
        UpdateNotesList();
        RemeasureNotesIfVisible();
    }

    private void AddNoteFromBox()
    {
        string text = (_noteBox?.Text ?? _noteDraft ?? "").Trim();
        if (text.Length == 0) return;

        if (_editingNoteId.Length > 0)
        {
            string id = _editingNoteId;
            int idx = _noteDueIndex;
            bool updateDue = idx != 0; // 0 — «Срок не менять»
            TimeSpan? newDue = idx <= 1 ? null : NoteDueFromIndex(idx - 1);
            ResetNoteEditor(clearBox: true);
            bool saved = _c.Timers.SaveReminder(id, text, newDue, updateDue);
            UpdateNotesList();
            if (!saved) RefreshCardBody(force: true);
            _noteBox?.Focus();
            return;
        }

        TimeSpan? due = NoteDueFromIndex(_noteDueIndex);
        _noteDraft = "";
        _noteDueIndex = 0;
        if (_noteBox != null) _noteBox.Text = "";
        _c.Timers.AddReminder(text, due);
        UpdateNoteChipLabels();
        StyleNoteChips();
        UpdateNotesList();
        _noteBox?.Focus();
    }

    private void UpdateNotesList()
    {
        var list = _dyn.NotesList;
        if (list == null) return;
        var items = _c.Timers.Reminders;
        if (_editingNoteId.Length > 0 && !items.Any(x => x.Id == _editingNoteId))
        {
            _editingNoteId = "";
            _noteDueIndex = 0;
            UpdateNoteChipLabels();
            StyleNoteChips();
        }

        // Подпись списка: если состав/текст/сроки/статусы не изменились — не пересобираем визуальное дерево.
        var sorted = items.OrderBy(x => x.Done).ThenBy(x => x.DueUtc ?? DateTime.MaxValue).ThenByDescending(x => x.CreatedUtc).ToList();
        var sigBuilder = new System.Text.StringBuilder(sorted.Count * 48 + 32);
        sigBuilder.Append("edit=").Append(_editingNoteId).Append('\n');
        foreach (var r in sorted)
            sigBuilder.Append(r.Id).Append('|').Append(r.Done ? '1' : '0').Append('|').Append(r.DueUtc?.Ticks ?? 0L).Append('|').Append(r.Text).Append('\n');
        string sig = sigBuilder.ToString();
        if (sig == _notesSig) return;
        _notesSig = sig;

        var t = T;
        list.Children.Clear();
        _noteDueLabels.Clear();
        if (items.Count == 0)
        {
            var empty = Ui.Text("Пока пусто. Добавьте заметку — а если выбрать время, остров напомнит о ней.", 12, t.SubBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 18);
            empty.TextAlignment = TextAlignment.Center;
            empty.Margin = new Thickness(12, 8, 12, 8);
            list.Children.Add(empty);
        }
        else
        {
            foreach (var r in sorted)
                list.Children.Add(BuildNoteRow(r, t));
        }
        RemeasureNotesIfVisible();
    }

    private Border BuildNoteRow(ReminderItem r, ThemeRuntime t)
    {
        var id = r.Id;
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // toggle done
        var doneIcon = Icons.Make(Icons.Check, 14, r.Done ? t.OnAccentBrush : Brushes.Transparent);
        var check = new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(12),
            Background = r.Done ? t.AccentBrush : Brushes.Transparent,
            BorderBrush = r.Done ? t.AccentBrush : t.SubBrush,
            BorderThickness = new Thickness(1.6),
            Child = doneIcon, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 11, 0), RenderTransformOrigin = new Point(0.5, 0.5),
        };
        check.MouseLeftButtonDown += (_, e) => { check.RenderTransform = new ScaleTransform(0.9, 0.9); e.Handled = true; };
        check.MouseLeftButtonUp += (_, e) => { check.RenderTransform = Transform.Identity; if (check.IsMouseOver) { _c.Timers.ToggleDone(id); } e.Handled = true; };
        Grid.SetColumn(check, 0);
        g.Children.Add(check);

        var col = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        var txt = Ui.Text(r.Text, 13, r.Done ? t.SubBrush : t.TextBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None, lineHeight: 18);
        if (r.Done) txt.TextDecorations = TextDecorations.Strikethrough;
        col.Children.Add(txt);
        string dueStr = TimerService.DueText(r, DateTime.Now, out bool urgent);
        if (r.DueUtc.HasValue || r.Done)
        {
            var due = Ui.Text(dueStr, 11, urgent ? t.AccentBrush : t.SubBrush, urgent ? FontWeights.SemiBold : FontWeights.Medium);
            due.Margin = new Thickness(0, 3, 0, 0);
            col.Children.Add(due);
            // Живое обновление подписи срока (секунды/минуты) без перестройки строки.
            if (r.DueUtc.HasValue && !r.Done)
                _noteDueLabels[id] = new NoteDueRef { Item = r, Label = due, Sig = (urgent ? "u|" : "n|") + dueStr };
        }
        Grid.SetColumn(col, 1);
        g.Children.Add(col);

        Border ActionBox(string iconData, double iconSize, Action onClick)
        {
            var ic = Icons.Make(iconData, iconSize, t.SubBrush);
            var box = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(9), Background = Brushes.Transparent, Child = ic, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
            box.MouseEnter += (_, _) => box.Background = A(t.Text, 0.07);
            box.MouseLeave += (_, _) => box.Background = Brushes.Transparent;
            box.MouseLeftButtonUp += (_, e) => { onClick(); e.Handled = true; };
            return box;
        }

        var edit = ActionBox(Icons.Edit, 15, () => BeginNoteEdit(r));
        var del = ActionBox(Icons.Delete, 16, () => _c.Timers.DeleteReminder(id));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(edit);
        actions.Children.Add(del);
        Grid.SetColumn(actions, 2);
        g.Children.Add(actions);

        bool editing = _editingNoteId == id;
        var b = Panel(g, 14, new Thickness(12, 9, 8, 9),
            editing ? A(t.Accent, 0.12) : (r.Done ? t.Brush(ThemeRuntime.WithAlpha(t.Inner, t.Inner.A / 255.0 * 0.6)) : t.InnerBrush),
            editing ? A(t.Accent, 0.45) : t.BorderBrush);
        b.Margin = new Thickness(0, 0, 0, 7);
        return b;
    }

    private void UpdateNotesDueDynamic()
    {
        if (_noteDueLabels.Count == 0) return;
        var now = DateTime.Now;
        var t = T;
        var accent = t.AccentBrush;
        var sub = t.SubBrush;
        foreach (var kv in _noteDueLabels)
        {
            var nr = kv.Value;
            var r = nr.Item;
            if (r.Done) continue;
            string dueStr = TimerService.DueText(r, now, out bool urgent);
            string sig = (urgent ? "u|" : "n|") + dueStr;
            if (sig == nr.Sig) continue;
            nr.Sig = sig;
            SetText(nr.Label, dueStr);
            SetFg(nr.Label, urgent ? accent : sub);
            SetWeight(nr.Label, urgent ? FontWeights.SemiBold : FontWeights.Medium);
        }
    }

    // ================= DESIGN TAB =================

    private FrameworkElement BuildDesignTab()
    {
        var t = T;
        var s = _c.Settings;
        var root = new StackPanel { Orientation = Orientation.Vertical };

        // ---- themes ----
        root.Children.Add(SectionTitle("Тема оформления", $"{Themes.All.Count} пресетов"));
        var grid = new Grid();
        for (int i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < (Themes.All.Count + 2) / 3; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < Themes.All.Count; i++)
        {
            var def = Themes.All[i];
            bool sel = string.Equals(def.Id, s.Theme, StringComparison.OrdinalIgnoreCase);
            Color bgc = ThemeRuntime.Parse(def.BgHex);
            Color txc = ThemeRuntime.Parse(def.TextHex);
            Color acc = ThemeRuntime.Parse(def.AccentHex);
            // превью: мини-пилюля с фоном темы, текстом и акцентом
            var mini = new Border { Height = 30, CornerRadius = new CornerRadius(10), Background = Ui.B(bgc), ClipToBounds = true };
            var mrow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = Ui.B(txc), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            var bar = new Border { Width = 22, Height = 5, CornerRadius = new CornerRadius(2.5), Background = Ui.B(acc), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            var dot2 = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = Ui.B(txc), Opacity = 0.45, VerticalAlignment = VerticalAlignment.Center };
            mrow.Children.Add(dot); mrow.Children.Add(bar); mrow.Children.Add(dot2);
            mini.Child = mrow;

            var name = Ui.Text(def.Name, 11.5, sel ? t.TextBrush : t.SubBrush, sel ? FontWeights.SemiBold : FontWeights.Medium);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.Margin = new Thickness(0, 5, 0, 0);
            name.TextAlignment = TextAlignment.Center;

            var stack = new StackPanel { Orientation = Orientation.Vertical };
            stack.Children.Add(mini);
            stack.Children.Add(name);

            string id = def.Id;
            var item = Ui.Pressable(stack, () => _c.UpdateSettings(x => { x.Theme = id; x.AccentOverride = ""; }, SettingsChangeKind.Theme),
                sel ? A(t.Accent, 0.13) : t.InnerBrush,
                sel ? A(t.Accent, 0.20) : t.TrackBrush,
                14, new Thickness(7, 7, 7, 7), sel ? t.AccentBrush : t.BorderBrush, sel ? 1.6 : 1.0, pressedScale: 0.96);
            item.Margin = new Thickness(0, 0, i % 3 == 2 ? 0 : 8, 8);
            Grid.SetRow(item, i / 3);
            Grid.SetColumn(item, i % 3);
            grid.Children.Add(item);
        }
        root.Children.Add(grid);

        // ---- accents ----
        root.Children.Add(SectionTitle("Акцентный цвет", "переопределяет цвет темы"));
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        string curAccent = s.AccentOverride ?? "";
        // «Авто»
        {
            bool sel = string.IsNullOrEmpty(curAccent);
            var ring = new Border
            {
                Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Margin = new Thickness(0, 0, 8, 8),
                BorderBrush = sel ? t.TextBrush : Brushes.Transparent, BorderThickness = new Thickness(2), Padding = new Thickness(3),
                Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = null,
            };
            var inner = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(t.Accent, 0.0), new GradientStop(t.Accent, 0.5),
                    new GradientStop(t.Subtext, 0.5), new GradientStop(t.Subtext, 1.0),
                }, new Point(0, 0), new Point(1, 1)),
            };
            ring.Child = inner;
            ring.MouseLeftButtonUp += (_, e) => { _c.UpdateSettings(x => x.AccentOverride = "", SettingsChangeKind.Theme); e.Handled = true; };
            wrap.Children.Add(ring);
        }
        foreach (var (name, hex) in Themes.AccentSwatches)
        {
            bool sel = string.Equals(curAccent, hex, StringComparison.OrdinalIgnoreCase);
            Color c = ThemeRuntime.Parse(hex);
            var ring = new Border
            {
                Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Margin = new Thickness(0, 0, 8, 8),
                BorderBrush = sel ? t.TextBrush : t.BorderBrush, BorderThickness = new Thickness(sel ? 2 : 1), Padding = new Thickness(3),
                Background = Brushes.Transparent, Cursor = Cursors.Hand,
            };
            ring.Child = new Border { CornerRadius = new CornerRadius(10), Background = Ui.B(c) };
            string h = hex;
            ring.MouseLeftButtonUp += (_, e) => { _c.UpdateSettings(x => x.AccentOverride = h, SettingsChangeKind.Theme); e.Handled = true; };
            wrap.Children.Add(ring);
        }
        root.Children.Add(wrap);

        // ---- sliders ----
        root.Children.Add(Spacer(6));
        _opacitySlider = null;
        _scaleSlider = null;
        root.Children.Add(BuildSliderRow("Прозрачность фона", $"{s.BgOpacity * 100:0}%", 0.45, 1.0, Math.Clamp(s.BgOpacity, 0.45, 1.0), out _dyn.OpacityValue, v =>
        {
            _c.SetBgOpacityLive(v);
            if (_dyn.OpacityValue != null) _dyn.OpacityValue.Text = $"{v * 100:0}%";
        }, v =>
        {
            _c.UpdateSettings(x => x.BgOpacity = v, SettingsChangeKind.Appearance);
        }, out _opacitySlider));
        root.Children.Add(BuildSliderRow("Размер острова", $"{s.Scale * 100:0}%", 0.8, 1.2, Math.Clamp(s.Scale, 0.8, 1.2), out _dyn.ScaleValue, v =>
        {
            _c.SetScaleLive(v);
            if (_dyn.ScaleValue != null) _dyn.ScaleValue.Text = $"{v * 100:0}%";
        }, v =>
        {
            _c.UpdateSettings(x => x.Scale = v, SettingsChangeKind.Appearance);
        }, out _scaleSlider));

        // ---- toggles ----
        root.Children.Add(Spacer(6));
        root.Children.Add(SectionTitle("Поведение", ""));

        void AddToggle(string title, string desc, bool value, Action<bool> set)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var st = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            st.Children.Add(Ui.Text(title, 12.5, t.TextBrush, FontWeights.SemiBold));
            var d = Ui.Text(desc, 11, t.SubBrush, FontWeights.Medium, wrap: TextWrapping.Wrap, trimming: TextTrimming.None);
            d.Margin = new Thickness(0, 2, 0, 0);
            st.Children.Add(d);
            g.Children.Add(st);
            var sw = new ToggleSwitch { ToolTip = null };
            sw.SetBrushes(t.TrackBrush, t.AccentBrush, t.Brush(ThemeRuntime.Mix(t.Text, t.Subtext, 0.5)), t.OnAccentBrush);
            sw.SetInitial(value);
            sw.Toggled += v => { try { set(v); } catch (Exception ex) { Log.Error("Переключатель", ex); } };
            Grid.SetColumn(sw, 1);
            g.Children.Add(sw);
            var row = Panel(g, 14, new Thickness(13, 9, 12, 9), t.Brush(ThemeRuntime.WithAlpha(t.Inner, (t.Inner.A / 255.0) * 0.75)), t.BorderBrush);
            row.Margin = new Thickness(0, 0, 0, 6);
            root.Children.Add(row);
        }

        AddToggle("Офисный режим (тихий)", "Не беспокоить, без звука и переводов буфера; остров остаётся компактным язычком и не отвлекает от работы", s.OfficeMode, v => _c.SetOfficeMode(v));
        AddToggle("Компактный режим поверх окон", "Прятать остров в маленький язычок у кромки, когда окно перекрывает верхний центр (вкладки браузера, заголовок окна)", s.AdaptiveCompact, v => _c.UpdateSettings(x => x.AdaptiveCompact = v, SettingsChangeKind.Behavior));
        AddToggle("Раскрывать при наведении", "Выкл. (по умолчанию): карточка открывается только по клику и не всплывает случайно поверх вкладок браузера", s.HoverToExpand, v => _c.UpdateSettings(x => x.HoverToExpand = v, SettingsChangeKind.Behavior));
        AddToggle("Скрывать в полноэкранном режиме", "Браузер, видео и игры на весь экран", s.AutoHideFullscreen, v => _c.UpdateSettings(x => x.AutoHideFullscreen = v, SettingsChangeKind.Behavior));
        AddToggle("Скрывать в играх", "Убирать остров во время игры, если игровой оверлей выключен", s.AutoHideGames, v => _c.UpdateSettings(x => x.AutoHideGames = v, SettingsChangeKind.Behavior));
        AddToggle("Игровой оверлей", "Компактная статистика ПК поверх игры; клик раскрывает карточку", s.GameOverlay, v => _c.UpdateSettings(x => x.GameOverlay = v, SettingsChangeKind.Behavior));
        AddToggle("Уведомления", "Всплывающие уведомления Windows на острове", s.ShowNotifications, v => _c.UpdateSettings(x => x.ShowNotifications = v, SettingsChangeKind.Behavior));
        AddToggle("Переводить уведомления", "Английский текст уведомлений → русский", s.TranslateNotifications, v => _c.UpdateSettings(x => x.TranslateNotifications = v, SettingsChangeKind.Behavior));
        AddToggle("Переводить буфер обмена", "Скопировали текст — перевод откроется сам", s.TranslateClipboard, v => _c.UpdateSettings(x => x.TranslateClipboard = v, SettingsChangeKind.Behavior));
        AddToggle("Звук", "Сигнал по таймеру и напоминаниям", s.Sound, v => _c.UpdateSettings(x => x.Sound = v, SettingsChangeKind.Behavior));
        AddToggle("Показывать на обоих мониторах", "Дублировать остров на всех экранах", s.BothMonitors, v => _c.UpdateSettings(x => x.BothMonitors = v, SettingsChangeKind.Monitors));
        AddToggle("Автозапуск с Windows", "Запускать при входе в систему", s.StartWithWindows, v => _c.SetStartWithWindows(v));
        AddToggle("Остров включён", "Показывать остров на рабочем столе", s.Enabled, v =>
        {
            _c.UpdateSettings(x => x.Enabled = v, SettingsChangeKind.Behavior);
            _c.SetEnabledVisible(v);
        });

        return root;
    }

    private FrameworkElement BuildSliderRow(string title, string initialValue, double min, double max, double value, out TextBlock valueText, Action<double> onChanged, Action<double> onCommit, out MiniSlider slider)
    {
        var t = T;
        var sp = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 0, 0, 10) };
        var head = new Grid { Width = 392 };
        var label = Ui.Text(title, 12.5, t.TextBrush, FontWeights.SemiBold);
        label.VerticalAlignment = VerticalAlignment.Center;
        valueText = Ui.Text(initialValue, 12, t.SubBrush, FontWeights.SemiBold, Ui.DisplayFont);
        valueText.HorizontalAlignment = HorizontalAlignment.Right;
        valueText.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(label);
        head.Children.Add(valueText);
        sp.Children.Add(head);

        var sl = new MiniSlider { Width = 392, Minimum = min, Maximum = max, Value = value, Margin = new Thickness(-8, 2, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        sl.SetBrushes(t.TrackBrush, t.AccentBrush, t.TextBrush);
        sl.ValueChanged += v => { try { onChanged(v); } catch (Exception ex) { Log.Error("Слайдер", ex); } };
        sl.DragCompleted += () =>
        {
            double v = sl.Value;
            Dispatcher.BeginInvoke(new Action(() => { try { onCommit(v); } catch (Exception ex) { Log.Error("Слайдер", ex); } }), System.Windows.Threading.DispatcherPriority.Background);
        };
        sp.Children.Add(sl);
        slider = sl;
        return sp;
    }

    private void EndNoteBoxRef()
    {
        _noteBox = null;
        _editingNoteId = "";
        _noteDueIndex = 0;
        _noteChips.Clear();
        _noteChipLabels.Clear();
        _noteHintText = null;
        _noteAddLabel = null;
        _noteCancelBtn = null;
    }

    private void EndTypingIfNoInput()
    {
        if (_typing && !(_alertViewItem == null && _tab == (int)TabId.Notes))
            EndTyping();
    }
}
