using System;
using System.Collections.Generic;

namespace TopIsland.Services;

/// <summary>
/// Сопоставляет источник медиа-сессии SMTC (AppUserModelId) с exe приложения на переднем плане.
/// Нужен для одного правила: поставленное на паузу видео/музыка не показывается в острове,
/// пока активно другое приложение.
/// </summary>
public static class MediaAppMatcher
{
    private static readonly (string Token, string[] Exes)[] Aliases =
    {
        ("chrome", new[] { "chrome" }),
        ("chromium", new[] { "chrome", "chromium" }),
        ("msedge", new[] { "msedge", "microsoftedge" }),
        ("microsoft edge", new[] { "msedge", "microsoftedge" }),
        ("microsoftedge", new[] { "msedge", "microsoftedge" }),
        ("firefox", new[] { "firefox" }),
        ("mozilla", new[] { "firefox" }),
        ("opera", new[] { "opera" }),
        ("brave", new[] { "brave" }),
        ("vivaldi", new[] { "vivaldi" }),
        ("yandexbrowser", new[] { "browser", "yandexbrowser", "yandex" }),
        ("yandex browser", new[] { "browser", "yandexbrowser", "yandex" }),
        ("yandexmusic", new[] { "yandexmusic", "yandex.music" }),
        ("yandex music", new[] { "yandexmusic", "yandex.music" }),
        ("yandex.music", new[] { "yandexmusic", "yandex.music" }),
        ("яндекс музыка", new[] { "yandexmusic", "yandex.music" }),
        ("яндекс.музыка", new[] { "yandexmusic", "yandex.music" }),
        ("spotify", new[] { "spotify" }),
        ("vlc", new[] { "vlc" }),
        ("aimp", new[] { "aimp" }),
        ("foobar", new[] { "foobar2000" }),
        ("musicbee", new[] { "musicbee" }),
        ("winamp", new[] { "winamp" }),
        ("itunes", new[] { "itunes" }),
        ("applemusic", new[] { "applemusic", "itunes" }),
        ("apple music", new[] { "applemusic", "itunes" }),
        ("telegram", new[] { "telegram" }),
        ("discord", new[] { "discord" }),
        ("deezer", new[] { "deezer" }),
        ("tidal", new[] { "tidal" }),
        ("mpc-hc", new[] { "mpc-hc64", "mpc-hc" }),
        ("mpchc", new[] { "mpc-hc64", "mpc-hc" }),
        ("mpc-be", new[] { "mpc-be64", "mpc-be" }),
        ("mpcbe", new[] { "mpc-be64", "mpc-be" }),
        ("potplayer", new[] { "potplayer64", "potplayermini64", "potplayer", "potplayermini" }),
        ("mpv", new[] { "mpv" }),
        ("zunemusic", new[] { "microsoft.media.player", "music.ui", "groovemusic" }),
        ("microsoft.media.player", new[] { "microsoft.media.player" }),
        ("microsoft.mediaplayer", new[] { "microsoft.media.player" }),
        ("zunevideo", new[] { "video.ui" }),
        ("music.ui", new[] { "music.ui" }),
        ("video.ui", new[] { "video.ui" }),
        ("wmplayer", new[] { "wmplayer" }),
        ("windows media player", new[] { "wmplayer" }),
        ("movies & tv", new[] { "video.ui" }),
    };

    // UWP-приложения (старые «Музыка»/«Видео»/новый Media Player) могут иметь окно,
    // принадлежащее ApplicationFrameHost.exe, — для них одного имени exe недостаточно.
    private static readonly string[] UwpMediaTokens = { "zunemusic", "zunevideo", "microsoft.media.player", "microsoft.mediaplayer" };

    // Слишком общие слова в AUMID — по ним нельзя заключать, что окно принадлежит тому же приложению.
    private static readonly HashSet<string> GenericTokens = new(StringComparer.Ordinal)
    {
        "microsoft", "windows", "google", "apple", "yandex", "browser", "player", "media", "music",
        "video", "desktop", "store", "application", "host", "frame", "classic", "preview",
    };

    private static readonly char[] Separators =
    {
        ' ', '.', ',', ';', ':', '-', '_', '!', '|', '/', '\\', '(', ')', '[', ']', '{', '}', '+', '&', '\'', '"', '@',
    };

    public static bool Matches(string? appId, string? foregroundExe)
    {
        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(foregroundExe)) return false;
        string app = appId.Trim().ToLowerInvariant();
        string exe = NormalizeStem(foregroundExe);
        if (exe.Length < 2) return false;

        foreach (var (token, exes) in Aliases)
        {
            if (!app.Contains(token, StringComparison.Ordinal)) continue;
            foreach (var candidate in exes)
                if (string.Equals(exe, candidate, StringComparison.Ordinal)) return true;
        }

        if (exe == "applicationframehost" && app.Contains('!'))
        {
            foreach (var token in UwpMediaTokens)
                if (app.Contains(token, StringComparison.Ordinal)) return true;
        }

        // Просто «Media Player» без уточнения — только новый проигрыватель Windows или старый wmplayer.
        if (app == "media player")
            return exe == "microsoft.media.player" || exe == "wmplayer" || exe == "music.ui";

        // Общее правило: AUMID обычно содержит имя exe или совпадает с его токеном
        // (Spotify.exe, AIMP.exe, Telegram.exe, MusicBee, PotPlayerMini64.exe…).
        if (exe.Length >= 3 && app == exe + ".exe") return true;
        foreach (var token in app.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Length < 3 || GenericTokens.Contains(token)) continue;
            if (string.Equals(token, exe, StringComparison.Ordinal)) return true;
            if (exe.StartsWith(token + ".", StringComparison.Ordinal) || token.StartsWith(exe + ".", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static string NormalizeStem(string exe)
    {
        string s;
        try { s = System.IO.Path.GetFileName(exe.Trim()); } catch { s = exe.Trim(); }
        s = s.ToLowerInvariant();
        if (s.EndsWith(".exe", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 4);
        return s;
    }
}
