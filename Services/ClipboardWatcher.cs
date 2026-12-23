using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;

namespace TopIsland.Services;

public sealed class ClipboardWatcher : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private DispatcherTimer? _timer;
    private uint _lastSeq;
    private readonly HashSet<string> _ignore = new();

    public event Action<string>? ForeignTextCopied;

    public ClipboardWatcher(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public void Start()
    {
        _lastSeq = NativeMethods.GetClipboardSequenceNumber();
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Background, (_, _) => Check(), _dispatcher);
        _timer.Start();
    }

    public void MarkOwnCopy(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        text = text.Trim();
        if (_ignore.Count > 24) _ignore.Clear();
        _ignore.Add(text);
    }

    private void Check()
    {
        try
        {
            uint seq = NativeMethods.GetClipboardSequenceNumber();
            if (seq == _lastSeq) return;

            string text;
            try
            {
                if (!System.Windows.Clipboard.ContainsText())
                {
                    // В буфере не текст — запоминаем последовательность, чтобы не опрашивать его вечно.
                    _lastSeq = seq;
                    return;
                }
                text = System.Windows.Clipboard.GetText() ?? "";
            }
            catch
            {
                // Буфер обмена занят другим приложением: НЕ сдвигаем _lastSeq,
                // чтобы прочитать это же копирование на следующем тике.
                return;
            }
            _lastSeq = seq;

            text = text.Trim();
            if (text.Length < 2 || text.Length > 650) return;
            if (_ignore.Remove(text)) return;
            if (LooksLikeNonText(text)) return;
            if (!TranslationService.NeedsTranslation(text)) return;
            ForeignTextCopied?.Invoke(text);
        }
        catch { }
    }

    private static bool LooksLikeNonText(string text)
    {
        if (!text.Any(char.IsLetter)) return true;
        string t = text.Trim();
        string lower = t.ToLowerInvariant();
        if (lower.StartsWith("http://") || lower.StartsWith("https://") || lower.StartsWith("www.")) return true;
        if (lower.StartsWith("c:\\") || lower.StartsWith("\\\\")) return true;
        // одна «склеенная» строка без пробелов — скорее всего токен/путь/код
        if (!t.Contains(' ') && !t.Contains('\n') && t.Length > 22) return true;
        int latin = t.Count(c => c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z');
        if (latin < 4) return true;
        return false;
    }

    public void Dispose()
    {
        _timer?.Stop();
    }
}
