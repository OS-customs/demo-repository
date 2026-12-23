using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Threading;

namespace TopIsland.Services;

public sealed class TimerService : IDisposable
{
    private const double MaxTimerMs = 6 * 3600_000.0;
    private readonly Dispatcher _dispatcher;
    private DispatcherTimer? _ticker;
    private readonly PersistedData _data;
    private DateTime _swStartUtc;
    private double _swBaseMs;
    private bool _swRunning;
    private readonly List<double> _laps = new();
    private DateTime? _timerEndUtc;
    private bool _timerRunning;
    private double _timerRemainingMs;
    private double _timerDurationMs;
    private bool _timerExpiredWhileClosed;
    private int _tickIntervalMs = 1000;

    public event Action? Tick;
    public event Action? StateChanged;
    public event Action? TimerFinished;
    public event Action<ReminderItem>? ReminderDue;

    public double TimerDurationMs => _timerDurationMs;
    /// <summary>
    /// Остаток таймера всегда считается от сохранённого времени окончания, пока таймер идёт:
    /// даже если тик планировщика задержался, интерфейс не «замирает» на старом значении.
    /// </summary>
    public double TimerRemainingMs
    {
        get
        {
            if (_timerRunning && _timerEndUtc.HasValue)
            {
                double rem = (_timerEndUtc.Value - DateTime.UtcNow).TotalMilliseconds;
                return Math.Clamp(rem, 0, _timerDurationMs);
            }
            return _timerRemainingMs;
        }
    }
    public bool TimerRunning => _timerRunning;
    public double TimerProgress => _timerDurationMs > 0 ? Math.Clamp(1.0 - TimerRemainingMs / _timerDurationMs, 0, 1) : 0;
    public bool StopwatchRunning => _swRunning;
    public double StopwatchElapsedMs => _swRunning ? _swBaseMs + (DateTime.UtcNow - _swStartUtc).TotalMilliseconds : _swBaseMs;
    public IReadOnlyList<double> Laps => _laps;
    public IReadOnlyList<ReminderItem> Reminders => _data.Reminders;

    public TimerService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _data = Storage.Load<PersistedData>(Storage.DataPath);
        _data.Reminders ??= new List<ReminderItem>();
        _timerDurationMs = Math.Clamp(_data.TimerDurationMs, 0, MaxTimerMs);
        if (_timerDurationMs <= 0) _timerDurationMs = 300000;
        if (_data.TimerRunning && _data.TimerEndUtc.HasValue)
        {
            double rem = (_data.TimerEndUtc.Value - DateTime.UtcNow).TotalMilliseconds;
            if (rem > 0)
            {
                _timerRunning = true;
                _timerEndUtc = _data.TimerEndUtc;
                _timerRemainingMs = Math.Min(rem, _timerDurationMs);
            }
            else
            {
                // Таймер истёк, пока приложение было закрыто: не теряем сигнал молча —
                // чистим сохранённое состояние и один раз покажем уведомление после старта.
                _timerRunning = false;
                _timerEndUtc = null;
                _timerRemainingMs = 0;
                _timerExpiredWhileClosed = true;
                PersistTimer();
            }
        }
        else
        {
            _timerRemainingMs = Math.Clamp(_data.TimerRemainingMs, 0, _timerDurationMs);
            if (_timerRemainingMs <= 0) _timerRemainingMs = _timerDurationMs;
        }
    }

    public void Start()
    {
        // Частый тик нужен только когда реально идёт отсчёт (таймер/секундомер) или вот-вот сработает
        // напоминание. В покое таймер просыпается раз в секунду и не дёргает UI.
        _ticker = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher) { Interval = TimeSpan.FromMilliseconds(1000) };
        _ticker.Tick += (_, _) => OnTick();
        _ticker.Start();
        RescheduleTicker();
        if (_timerExpiredWhileClosed)
        {
            _timerExpiredWhileClosed = false;
            // Подписчики уже подключены (AppController.Start), но отложим событие до завершения старта.
            _dispatcher.BeginInvoke(new Action(() =>
            {
                StateChanged?.Invoke();
                TimerFinished?.Invoke();
            }), DispatcherPriority.Background);
        }
    }

    private void RescheduleTicker()
    {
        if (_ticker == null) return;
        int ms = 1000;
        if (_swRunning)
        {
            ms = 100; // десятые доли секунды
        }
        else if (_timerRunning)
        {
            ms = 200;
        }
        else
        {
            var now = DateTime.UtcNow;
            foreach (var r in _data.Reminders)
            {
                if (r.Done || r.Notified || !r.DueUtc.HasValue) continue;
                if ((r.DueUtc.Value - now).TotalMilliseconds <= 2500) { ms = 200; break; }
            }
        }
        if (ms == _tickIntervalMs && _ticker.IsEnabled) return;
        _tickIntervalMs = ms;
        _ticker.Stop();
        _ticker.Interval = TimeSpan.FromMilliseconds(ms);
        _ticker.Start();
    }

    private void OnTick()
    {
        if (_timerRunning && _timerEndUtc.HasValue)
        {
            double rem = TimerRemainingMs;
            if (rem <= 0)
            {
                _timerRunning = false;
                _timerEndUtc = null;
                _timerRemainingMs = 0;
                PersistTimer();
                StateChanged?.Invoke();
                TimerFinished?.Invoke();
            }
            else
            {
                _timerRemainingMs = Math.Min(rem, _timerDurationMs);
            }
        }

        var now = DateTime.UtcNow;
        List<ReminderItem>? due = null;
        foreach (var r in _data.Reminders)
        {
            if (!r.Done && r.DueUtc.HasValue && !r.Notified && r.DueUtc.Value <= now)
            {
                r.Notified = true;
                (due ??= new List<ReminderItem>()).Add(r);
            }
        }
        if (due != null)
        {
            SaveData();
            StateChanged?.Invoke();
            foreach (var r in due) ReminderDue?.Invoke(r);
        }

        // В покое (нет активного таймера/секундомера) UI-тик не нужен: состояние меняется только по событиям.
        if (_timerRunning || _swRunning) Tick?.Invoke();
        RescheduleTicker();
    }

    // ---------------- Таймер ----------------

    public void SetTimerMinutes(double minutes) => SetTimerMs(minutes * 60000.0);

    public void SetTimerMs(double ms)
    {
        if (_timerRunning) return;
        _timerDurationMs = Math.Clamp(ms, 0, MaxTimerMs);
        if (_timerDurationMs < 1000) _timerDurationMs = 0;
        _timerRemainingMs = _timerDurationMs;
        PersistTimer();
        StateChanged?.Invoke();
    }

    public void AdjustTimerMinutes(int deltaMinutes)
    {
        if (_timerRunning) return;
        double cur = _timerDurationMs <= 0 ? 5 * 60000.0 : _timerDurationMs;
        double next = Math.Clamp(cur + deltaMinutes * 60000.0, 60000.0, MaxTimerMs);
        _timerDurationMs = next;
        _timerRemainingMs = next;
        PersistTimer();
        StateChanged?.Invoke();
    }

    public void TimerStart()
    {
        if (_timerRunning) return;
        if (_timerRemainingMs <= 0) _timerRemainingMs = _timerDurationMs;
        if (_timerRemainingMs <= 0) return;
        _timerEndUtc = DateTime.UtcNow.AddMilliseconds(_timerRemainingMs);
        _timerRunning = true;
        PersistTimer();
        RescheduleTicker();
        StateChanged?.Invoke();
    }

    public void TimerPause()
    {
        if (!_timerRunning) return;
        _timerRemainingMs = TimerRemainingMs;
        _timerRunning = false;
        _timerEndUtc = null;
        PersistTimer();
        RescheduleTicker();
        StateChanged?.Invoke();
    }

    public void TimerToggle()
    {
        if (_timerRunning) TimerPause(); else TimerStart();
    }

    public void TimerReset()
    {
        _timerRunning = false;
        _timerEndUtc = null;
        _timerRemainingMs = _timerDurationMs;
        PersistTimer();
        RescheduleTicker();
        StateChanged?.Invoke();
    }

    private void PersistTimer()
    {
        _data.TimerDurationMs = _timerDurationMs;
        _data.TimerRemainingMs = _timerRemainingMs;
        _data.TimerEndUtc = _timerEndUtc;
        _data.TimerRunning = _timerRunning;
        SaveData();
    }

    // ---------------- Секундомер ----------------

    public void StopwatchToggle()
    {
        if (_swRunning)
        {
            _swBaseMs += (DateTime.UtcNow - _swStartUtc).TotalMilliseconds;
            _swRunning = false;
        }
        else
        {
            _swStartUtc = DateTime.UtcNow;
            _swRunning = true;
        }
        RescheduleTicker();
        StateChanged?.Invoke();
    }

    public void StopwatchReset()
    {
        _swRunning = false;
        _swBaseMs = 0;
        _laps.Clear();
        RescheduleTicker();
        StateChanged?.Invoke();
    }

    public void StopwatchLap()
    {
        if (_swBaseMs <= 0 && !_swRunning) return;
        _laps.Insert(0, StopwatchElapsedMs);
        if (_laps.Count > 40) _laps.RemoveAt(_laps.Count - 1);
        StateChanged?.Invoke();
    }

    // ---------------- Заметки и напоминания ----------------

    public ReminderItem AddReminder(string text, TimeSpan? inFuture)
    {
        var r = new ReminderItem
        {
            Text = text.Trim(),
            DueUtc = inFuture.HasValue ? DateTime.UtcNow + inFuture.Value : null,
            CreatedUtc = DateTime.UtcNow,
        };
        _data.Reminders.Insert(0, r);
        SaveData();
        RescheduleTicker();
        StateChanged?.Invoke();
        return r;
    }

    /// <summary>Меняет текст заметки; срок напоминания обновляется только если updateDue = true (иначе сохраняется прежний).</summary>
    public bool SaveReminder(string id, string text, TimeSpan? newDue, bool updateDue)
    {
        var r = _data.Reminders.FirstOrDefault(x => x.Id == id);
        if (r == null) return false;
        text = text.Trim();
        if (text.Length == 0) return false;
        r.Text = text;
        if (updateDue)
        {
            r.DueUtc = newDue.HasValue ? DateTime.UtcNow + newDue.Value : null;
            r.Notified = false;
        }
        SaveData();
        RescheduleTicker();
        StateChanged?.Invoke();
        return true;
    }

    public void ToggleDone(string id)
    {
        var r = _data.Reminders.FirstOrDefault(x => x.Id == id);
        if (r == null) return;
        r.Done = !r.Done;
        // Снятие галочки с напоминания снова делает его активным — в том числе если срок уже прошёл.
        if (!r.Done && r.DueUtc.HasValue) r.Notified = false;
        SaveData();
        RescheduleTicker();
        StateChanged?.Invoke();
    }

    public void DeleteReminder(string id)
    {
        if (_data.Reminders.RemoveAll(x => x.Id == id) > 0)
        {
            SaveData();
            RescheduleTicker();
            StateChanged?.Invoke();
        }
    }

    public void ClearCompleted()
    {
        if (_data.Reminders.RemoveAll(x => x.Done) > 0)
        {
            SaveData();
            RescheduleTicker();
            StateChanged?.Invoke();
        }
    }

    private void SaveData() => Storage.Save(Storage.DataPath, _data);

    // ---------------- Форматирование ----------------

    public static string FormatMs(double ms)
    {
        if (ms < 0) ms = 0;
        var ts = TimeSpan.FromMilliseconds(ms);
        if (ts.TotalHours >= 1) return $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}";
        return $"{ts.Minutes:00}:{ts.Seconds:00}";
    }

    public static string FormatStopwatch(double ms)
    {
        if (ms < 0) ms = 0;
        var ts = TimeSpan.FromMilliseconds(ms);
        int tenths = ts.Milliseconds / 100;
        if (ts.TotalHours >= 1) return $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}.{tenths}";
        return $"{ts.Minutes:00}:{ts.Seconds:00}.{tenths}";
    }

    public static string FormatDurationLabel(double ms)
    {
        var ts = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        if (ts.TotalHours >= 1) return ts.Minutes == 0 ? $"{(int)ts.TotalHours} ч" : $"{(int)ts.TotalHours} ч {ts.Minutes} мин";
        if (ts.TotalMinutes >= 1) return $"{(int)ts.TotalMinutes} мин";
        return $"{(int)ts.TotalSeconds} сек";
    }

    public static string DueText(ReminderItem r, DateTime nowLocal, out bool urgent)
    {
        urgent = false;
        if (!r.DueUtc.HasValue) return "заметка";
        if (r.Done) return "готово";
        var rem = r.DueUtc.Value - DateTime.UtcNow;
        if (rem <= TimeSpan.Zero)
        {
            urgent = true;
            return "пора!";
        }
        if (rem.TotalSeconds < 3600) return "через " + FormatMs(rem.TotalMilliseconds);
        var dueLocal = r.DueUtc.Value.ToLocalTime();
        if (dueLocal.Date == nowLocal.Date) return "сегодня в " + dueLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (dueLocal.Date == nowLocal.Date.AddDays(1)) return "завтра в " + dueLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
        return dueLocal.ToString("dd.MM в HH:mm", CultureInfo.InvariantCulture);
    }

    public void Dispose()
    {
        _ticker?.Stop();
    }
}
