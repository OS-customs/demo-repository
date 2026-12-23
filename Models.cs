using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Media;
using Color = System.Windows.Media.Color;

namespace TopIsland;

public sealed class AppSettings
{
    public string Theme { get; set; } = "classic";
    public string AccentOverride { get; set; } = "";
    public double BgOpacity { get; set; } = 1.0;
    public double Scale { get; set; } = 1.0;
    public bool AutoHideFullscreen { get; set; } = true;
    public bool AutoHideGames { get; set; } = false;
    public bool GameOverlay { get; set; } = true;
    public bool ShowNotifications { get; set; } = true;
    public bool TranslateNotifications { get; set; } = true;
    public bool TranslateClipboard { get; set; } = true;
    public bool Sound { get; set; } = true;
    public bool BothMonitors { get; set; } = true;
    public bool StartWithWindows { get; set; } = true;
    public bool Enabled { get; set; } = true;
    public bool AdaptiveCompact { get; set; } = true;
    public bool HoverToExpand { get; set; } = false;
    public bool OfficeMode { get; set; } = false;
    public bool DoNotDisturb { get; set; } = false;
}

public sealed class ReminderItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Text { get; set; } = "";
    public DateTime? DueUtc { get; set; }
    public bool Done { get; set; }
    public bool Notified { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class PersistedData
{
    public double TimerDurationMs { get; set; } = 300000;
    public double TimerRemainingMs { get; set; } = 300000;
    public DateTime? TimerEndUtc { get; set; }
    public bool TimerRunning { get; set; }
    public List<ReminderItem> Reminders { get; set; } = new();
}

public sealed class ThemeDef
{
    public string Id { get; init; } = "classic";
    public string Name { get; init; } = "Classic";
    public string BgHex { get; init; } = "#121214";
    public string TextHex { get; init; } = "#F7F7FA";
    public string SubHex { get; init; } = "#A2A4AE";
    public string AccentHex { get; init; } = "#FF6A5C";
    public string OnAccentHex { get; init; } = "#1A0806";
    public double BaseAlpha { get; init; } = 0.93;
    public bool IsLight { get; init; }
}

public sealed class ThemeRuntime
{
    public ThemeDef Def { get; init; } = new();
    public Color Bg { get; init; }
    public Color Text { get; init; }
    public Color Subtext { get; init; }
    public Color Accent { get; init; }
    public Color OnAccent { get; init; }
    public Color Border { get; init; }
    public Color Inner { get; init; }
    public Color Track { get; init; }
    public bool IsLight { get; init; }

    public static Color Parse(string hex, byte alpha = 255)
    {
        hex = (hex ?? "").Trim().TrimStart('#');
        if (hex.Length == 8) hex = hex.Substring(2);
        if (hex.Length != 6) return System.Windows.Media.Color.FromArgb(alpha, 255, 255, 255);
        try
        {
            byte r = Convert.ToByte(hex.Substring(0, 2), 16);
            byte g = Convert.ToByte(hex.Substring(2, 2), 16);
            byte b = Convert.ToByte(hex.Substring(4, 2), 16);
            return System.Windows.Media.Color.FromArgb(alpha, r, g, b);
        }
        catch { return System.Windows.Media.Color.FromArgb(alpha, 255, 255, 255); }
    }

    public static Color WithAlpha(Color c, double a)
        => System.Windows.Media.Color.FromArgb((byte)Math.Clamp((int)Math.Round(a * 255), 0, 255), c.R, c.G, c.B);

    public static Color Mix(Color a, Color b, double t)
        => System.Windows.Media.Color.FromArgb(
            (byte)Math.Round(a.A + (b.A - a.A) * t),
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));

    public static ThemeRuntime Resolve(AppSettings s)
    {
        var def = Themes.Find(s.Theme);
        Color bg = Parse(def.BgHex);
        Color text = Parse(def.TextHex);
        Color sub = Parse(def.SubHex);
        Color accent = Parse(def.AccentHex);
        Color onAccent = Parse(def.OnAccentHex);
        Color bgTint = def.IsLight ? Colors.White : Colors.Black;

        if (!string.IsNullOrWhiteSpace(s.AccentOverride))
        {
            var ov = Parse(s.AccentOverride);
            if (ov.A > 0)
            {
                accent = ov;
                double lum = (0.299 * ov.R + 0.587 * ov.G + 0.114 * ov.B) / 255.0;
                onAccent = lum > 0.62 ? Parse("#141416") : Parse("#FFFFFF");
            }
        }

        double alpha = Math.Clamp(def.BaseAlpha * Math.Clamp(s.BgOpacity, 0.35, 1.0), 0.25, 1.0);
        // Light theme: tint border/inner a bit darker; dark themes: tint with text color
        Color tint = def.IsLight ? Parse("#000000") : Mix(Colors.White, sub, 0.25);
        return new ThemeRuntime
        {
            Def = def,
            Bg = WithAlpha(Mix(bg, bgTint, 0.0), alpha),
            Text = text,
            Subtext = sub,
            Accent = accent,
            OnAccent = onAccent,
            Border = WithAlpha(tint, def.IsLight ? 0.10 : 0.13),
            Inner = WithAlpha(tint, def.IsLight ? 0.055 : 0.075),
            Track = WithAlpha(tint, def.IsLight ? 0.13 : 0.16),
            IsLight = def.IsLight,
        };
    }

    public SolidColorBrush Brush(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    // Кисти темы кэшируются: раньше каждое обращение (в т.ч. каждый тик динамики) создавало новый SolidColorBrush.
    private SolidColorBrush? _textB, _subB, _accentB, _onAccentB, _bgB, _borderB, _innerB, _trackB;
    public SolidColorBrush TextBrush => _textB ??= Brush(Text);
    public SolidColorBrush SubBrush => _subB ??= Brush(Subtext);
    public SolidColorBrush AccentBrush => _accentB ??= Brush(Accent);
    public SolidColorBrush OnAccentBrush => _onAccentB ??= Brush(OnAccent);
    public SolidColorBrush BgBrush => _bgB ??= Brush(Bg);
    public SolidColorBrush BorderBrush => _borderB ??= Brush(Border);
    public SolidColorBrush InnerBrush => _innerB ??= Brush(Inner);
    public SolidColorBrush TrackBrush => _trackB ??= Brush(Track);
}

public static class Themes
{
    public static readonly List<ThemeDef> All = new()
    {
        new() { Id = "classic", Name = "Classic", BgHex = "#121214", TextHex = "#F7F7FA", SubHex = "#A2A4AE", AccentHex = "#FF6A5C", OnAccentHex = "#1A0806", BaseAlpha = 0.93 },
        new() { Id = "blur",    Name = "Blur",    BgHex = "#1B1D26", TextHex = "#FFFFFF", SubHex = "#B7BCCB", AccentHex = "#8FB8FF", OnAccentHex = "#0A1220", BaseAlpha = 0.74 },
        new() { Id = "glass",   Name = "Glass",   BgHex = "#22232B", TextHex = "#FFFFFF", SubHex = "#C7CBDA", AccentHex = "#FFFFFF", OnAccentHex = "#131318", BaseAlpha = 0.56 },
        new() { Id = "red",     Name = "Red",     BgHex = "#190A0A", TextHex = "#FF6B60", SubHex = "#C26C65", AccentHex = "#FF4D4D", OnAccentHex = "#250707", BaseAlpha = 0.93 },
        new() { Id = "green",   Name = "Green",   BgHex = "#0A1810", TextHex = "#3BE08A", SubHex = "#62A686", AccentHex = "#25D36C", OnAccentHex = "#04170C", BaseAlpha = 0.93 },
        new() { Id = "yellow",  Name = "Yellow",  BgHex = "#171406", TextHex = "#FFD43B", SubHex = "#B9A455", AccentHex = "#FFC107", OnAccentHex = "#1F1802", BaseAlpha = 0.93 },
        new() { Id = "violet",  Name = "Violet",  BgHex = "#110D22", TextHex = "#B49BFF", SubHex = "#8D7DB9", AccentHex = "#8B5CF6", OnAccentHex = "#FFFFFF", BaseAlpha = 0.93 },
        new() { Id = "pink",    Name = "Pink",    BgHex = "#1B0C16", TextHex = "#FF8FD0", SubHex = "#C47AA4", AccentHex = "#F472B6", OnAccentHex = "#2A0A1B", BaseAlpha = 0.93 },
        new() { Id = "light",   Name = "Light",   BgHex = "#F2F2F5", TextHex = "#1B1B1F", SubHex = "#6B6B73", AccentHex = "#FF5A4F", OnAccentHex = "#FFFFFF", BaseAlpha = 0.96, IsLight = true },
        new() { Id = "navy",    Name = "Navy night", BgHex = "#0A1328", TextHex = "#E3EDFF", SubHex = "#8698BA", AccentHex = "#5B9BFF", OnAccentHex = "#061224", BaseAlpha = 0.93 },
        new() { Id = "mint",    Name = "Mint",    BgHex = "#081C18", TextHex = "#4DE0B1", SubHex = "#59A592", AccentHex = "#2DD4BF", OnAccentHex = "#04211C", BaseAlpha = 0.93 },
        new() { Id = "aurora",  Name = "Aurora",  BgHex = "#0C1424", TextHex = "#EAF2FF", SubHex = "#8FA3C4", AccentHex = "#5EEAD4", OnAccentHex = "#04201C", BaseAlpha = 0.92 },
        new() { Id = "sunset",  Name = "Sunset",  BgHex = "#200F16", TextHex = "#FFE4D2", SubHex = "#C79A96", AccentHex = "#FF8A4C", OnAccentHex = "#2A1004", BaseAlpha = 0.93 },
        new() { Id = "graphite",Name = "Graphite",BgHex = "#1B1C20", TextHex = "#F2F3F5", SubHex = "#9A9DA6", AccentHex = "#60A5FA", OnAccentHex = "#08182E", BaseAlpha = 0.94 },
    };

    public static readonly (string Name, string Hex)[] AccentSwatches =
    {
        ("Белый", "#F5F5F7"), ("Коралл", "#FF6A5C"), ("Красный", "#FF4D4D"), ("Оранжевый", "#FF9F43"),
        ("Жёлтый", "#FFD43B"), ("Зелёный", "#34D37A"), ("Минт", "#2DD4BF"), ("Голубой", "#38BDF8"),
        ("Синий", "#5B9BFF"), ("Фиолетовый", "#8B5CF6"), ("Розовый", "#F472B6"),
        ("Лайм", "#A3E635"), ("Индиго", "#6366F1"), ("Бирюза", "#22D3EE"), ("Персик", "#FF8A65"), ("Аметист", "#A78BFA"),
    };

    public static ThemeDef Find(string id)
    {
        foreach (var t in All) if (string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) return t;
        return All[0];
    }
}

public sealed class WeatherInfo
{
    public bool HasData { get; set; }
    public double Temp { get; set; }
    public string Description { get; set; } = "";
    public string City { get; set; } = "Санкт-Петербург";
    public int Code { get; set; }
    public string Category { get; set; } = "sun";
    public DateTime UpdatedUtc { get; set; }
    public string TempText => HasData ? (Temp > 0 ? $"+{Math.Round(Temp):0}°" : $"{Math.Round(Temp):0}°") : "—°";
}

public sealed class StatsSnapshot
{
    public double Cpu { get; set; }
    public double RamPercent { get; set; }
    public double RamUsedGb { get; set; }
    public double RamTotalGb { get; set; }
    public double DiskPercent { get; set; }
    public double DiskUsedGb { get; set; }
    public double DiskTotalGb { get; set; }
    public bool HasBattery { get; set; }
    public int BatteryPercent { get; set; }
    public bool OnAc { get; set; }
    public bool HasGpu { get; set; }
    public string GpuName { get; set; } = "";
    public double GpuUtil { get; set; }
    public double GpuTemp { get; set; }
    public double GpuMemUsedMb { get; set; }
    public double GpuMemTotalMb { get; set; }
    public int PingMs { get; set; } = -1;
}

public sealed class MediaSnapshot
{
    public bool HasMedia { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string AppId { get; set; } = "";
    public string AppName { get; set; } = "";
    public bool IsPlaying { get; set; }
    public TimeSpan Position { get; set; }
    public TimeSpan Duration { get; set; }
    public bool CanNext { get; set; }
    public bool CanPrev { get; set; }
    public bool Shuffle { get; set; }
    public int RepeatMode { get; set; } // 0 none, 1 track, 2 list
    public ImageSource? Art { get; set; }
    public string ArtKey { get; set; } = "";
    public bool IsMuted { get; set; }
    public double Volume { get; set; } = 0.5;
    public DateTime SampledAt { get; set; } = DateTime.Now;
    public string TrackKey => $"{AppId}|{Title}|{Artist}|{Album}";
}

public sealed class TranslationResult
{
    public bool Ok { get; set; }
    public string Original { get; set; } = "";
    public string Translated { get; set; } = "";
    public string SourceLang { get; set; } = "";
    public string TargetLang { get; set; } = "ru";
    public string Provider { get; set; } = "Google Переводчик";
}

public enum AlertKind { Notification, ClipboardTranslation, TimerDone, ReminderDue }

public sealed class AlertItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public AlertKind Kind { get; set; }
    public string Eyebrow { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string? TranslatedTitle { get; set; }
    public string? TranslatedBody { get; set; }
    public string? TranslatedText { get; set; }
    public string? SourceLang { get; set; }
    public string Provider { get; set; } = "";
    public DateTime Time { get; set; } = DateTime.Now;
    public ImageSource? Avatar { get; set; }
    public string? AvatarUri { get; set; }
    public string AvatarLetter { get; set; } = "";
    public uint AvatarColor { get; set; } = 0xFF6A5C;
    public string AppName { get; set; } = "";
    public string AppId { get; set; } = "";
    public string? ReminderId { get; set; }
    public bool TranslationPending { get; set; }

    public bool HasTranslation => !string.IsNullOrWhiteSpace(TranslatedBody) || !string.IsNullOrWhiteSpace(TranslatedText);
    public string CopyText => !string.IsNullOrWhiteSpace(TranslatedText) ? TranslatedText! : (!string.IsNullOrWhiteSpace(TranslatedBody) ? TranslatedBody! : Body);
}

public sealed class MonitorInfo
{
    public string DeviceName { get; set; } = "";
    public Rectangle BoundsPx { get; set; }
    public bool IsPrimary { get; set; }
    public double Scale { get; set; } = 1.0;
    public int Dpi { get; set; } = 96;
    public int CenterX => BoundsPx.Left + BoundsPx.Width / 2;
}
