using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace TopIsland.Services;

public sealed class TranslationService : IDisposable
{
    private readonly HttpClient _http;
    private readonly Dictionary<string, TranslationResult> _cache = new();
    private const int MaxCache = 120;

    public TranslationService()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "ru-RU,ru;q=0.9,en;q=0.8");
    }

    public static bool NeedsTranslation(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        int latin = 0, cyr = 0, otherLetters = 0;
        foreach (char ch in text)
        {
            if (ch >= 'A' && ch <= 'Z' || ch >= 'a' && ch <= 'z') latin++;
            else if (ch >= 'А' && ch <= 'я' || ch == 'Ё' || ch == 'ё') cyr++;
            else if (char.IsLetter(ch)) otherLetters++;
        }
        if (latin < 4) return false;
        // Латиница должна заметно преобладать над кириллицей
        return latin > cyr && latin >= otherLetters;
    }

    public static string LangUpper(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Equals("auto", StringComparison.OrdinalIgnoreCase)) return "";
        code = code.Trim();
        return code.Length <= 3 ? code.ToUpperInvariant() : code.Substring(0, 2).ToUpperInvariant();
    }

    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string s = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        while (s.Contains("\n\n\n")) s = s.Replace("\n\n\n", "\n\n");
        if (s.Length > 700) s = s.Substring(0, 700);
        return s;
    }

    public async Task<TranslationResult> TranslateAsync(string text)
    {
        text = Clean(text);
        if (!NeedsTranslation(text)) return new TranslationResult { Ok = false, Original = text };
        lock (_cache) { if (_cache.TryGetValue(text, out var cached)) return cached; }

        TranslationResult? res = null;
        try { res = await TryGoogleAsync(text); } catch { }
        if (res == null || !res.Ok) { try { res = await TryMyMemoryAsync(text); } catch { } }
        if (res == null) res = new TranslationResult { Ok = false, Original = text };
        res.Original = text;

        if (res.Ok && !string.IsNullOrWhiteSpace(res.Translated))
        {
            lock (_cache)
            {
                if (_cache.Count >= MaxCache) _cache.Clear();
                _cache[text] = res;
            }
            return res;
        }
        return res;
    }

    private async Task<TranslationResult?> TryGoogleAsync(string text)
    {
        string url = "https://clients5.google.com/translate_a/t?client=dict-chrome-ex&sl=auto&tl=ru&q=" + Uri.EscapeDataString(text);
        using var resp = await _http.GetAsync(url);
        if (!resp.IsSuccessStatusCode) return null;
        string body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0) return null;
        string translated = "";
        string lang = "";
        var first = root[0];
        if (first.ValueKind == JsonValueKind.Array)
        {
            // [["перевод","en"]] или [["перевод","en"], ...]
            var sb = new System.Text.StringBuilder();
            foreach (var item in root.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() > 0 && item[0].ValueKind == JsonValueKind.String)
                    sb.Append(item[0].GetString());
                else if (item.ValueKind == JsonValueKind.String)
                    sb.Append(item.GetString());
                if (lang.Length == 0 && item.ValueKind == JsonValueKind.Array && item.GetArrayLength() > 1 && item[1].ValueKind == JsonValueKind.String)
                    lang = item[1].GetString() ?? "";
            }
            translated = sb.ToString();
        }
        else if (first.ValueKind == JsonValueKind.String)
        {
            translated = first.GetString() ?? "";
            if (root.GetArrayLength() > 1 && root[1].ValueKind == JsonValueKind.String) lang = root[1].GetString() ?? "";
        }
        if (string.IsNullOrWhiteSpace(translated)) return null;
        // Если язык определён как русский — перевод не нужен
        if (string.Equals(lang, "ru", StringComparison.OrdinalIgnoreCase)) return null;
        return new TranslationResult
        {
            Ok = true,
            Translated = translated.Trim(),
            SourceLang = string.IsNullOrEmpty(lang) ? "en" : lang,
            TargetLang = "ru",
            Provider = "Google Переводчик",
        };
    }

    private async Task<TranslationResult?> TryMyMemoryAsync(string text)
    {
        string url = "https://api.mymemory.translated.net/get?q=" + Uri.EscapeDataString(text) + "&langpair=en|ru";
        using var resp = await _http.GetAsync(url);
        if (!resp.IsSuccessStatusCode) return null;
        string body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (!root.TryGetProperty("responseData", out var rd)) return null;
        if (!rd.TryGetProperty("translatedText", out var tt)) return null;
        string translated = tt.GetString() ?? "";
        if (string.IsNullOrWhiteSpace(translated)) return null;
        if (root.TryGetProperty("responseStatus", out var st) && st.ValueKind == JsonValueKind.Number && st.GetInt32() != 200) return null;
        return new TranslationResult
        {
            Ok = true,
            Translated = translated.Trim(),
            SourceLang = "en",
            TargetLang = "ru",
            Provider = "MyMemory",
        };
    }

    public void Dispose() => _http.Dispose();
}
