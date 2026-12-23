using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace TopIsland.Services;

/// <summary>
/// Publishes the active theme palette so the macOS-style dock/tray Windhawk mod
/// can wear the same colors. The mod polls this small file and restyles the
/// dock, the tray pill and the weather pill.
/// </summary>
public static class ThemeBridge
{
    public static string PalettePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TopIsland", "theme.ini");

    public static void Publish(ThemeRuntime t)
    {
        try
        {
            var sb = new StringBuilder(160);
            sb.Append("id=").Append(t.Def.Id).Append('\n');
            sb.Append("bg=#").Append(Hex(t.Bg.R)).Append(Hex(t.Bg.G)).Append(Hex(t.Bg.B)).Append('\n');
            sb.Append("opacity=").Append(((int)Math.Round(t.Bg.A / 255.0 * 100.0)).ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("accent=#").Append(Hex(t.Accent.R)).Append(Hex(t.Accent.G)).Append(Hex(t.Accent.B)).Append('\n');
            sb.Append("text=#").Append(Hex(t.Text.R)).Append(Hex(t.Text.G)).Append(Hex(t.Text.B)).Append('\n');
            sb.Append("light=").Append(t.IsLight ? "1" : "0").Append('\n');

            var path = PalettePath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            File.Move(tmp, path, true);
        }
        catch
        {
            // Theme sync with the dock is best-effort; never let it break the island.
        }
    }

    private static string Hex(byte v) => v.ToString("X2", CultureInfo.InvariantCulture);
}
