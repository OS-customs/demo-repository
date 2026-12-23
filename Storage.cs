using System;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace TopIsland;

public static class Log
{
    private static readonly object Gate = new();
    private static string? _path;

    public static string DataDir
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TopIsland");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string LocalDir
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TopIsland");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static string LogPath => _path ??= Path.Combine(LocalDir, "top_island.log");

    public static void Info(string msg) => Write("INFO", msg);
    public static void Error(string msg, Exception? ex = null)
        => Write("ERROR", ex == null ? msg : msg + " :: " + ex.GetType().Name + ": " + ex.Message + (ex.StackTrace != null ? " | " + ex.StackTrace.Split('\n')[0].Trim() : ""));

    private static void Write(string level, string msg)
    {
        try
        {
            lock (Gate)
            {
                var fi = new FileInfo(LogPath);
                if (fi.Exists && fi.Length > 400_000) fi.Delete();
                File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {msg}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch { /* logging must never crash the app */ }
    }
}

public static class Storage
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static string SettingsPath => Path.Combine(Log.DataDir, "settings.json");
    public static string DataPath => Path.Combine(Log.DataDir, "data.json");

    public static T Load<T>(string path) where T : new()
    {
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path, Encoding.UTF8);
                var obj = JsonSerializer.Deserialize<T>(json, Options);
                if (obj != null) return obj;
            }
        }
        catch (Exception ex) { Log.Error("Не удалось прочитать " + Path.GetFileName(path), ex); }
        return new T();
    }

    public static void Save<T>(string path, T value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var json = JsonSerializer.Serialize(value, Options);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, json, Encoding.UTF8);
            File.Move(tmp, path, true);
        }
        catch (Exception ex) { Log.Error("Не удалось сохранить " + Path.GetFileName(path), ex); }
    }
}
