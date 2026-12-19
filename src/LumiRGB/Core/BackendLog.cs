using System.IO;

namespace LumiRGB.Core;

/// <summary>
/// Tiny append-only log for backend troubleshooting: %LOCALAPPDATA%\LumiRGB\lumirgb.log
/// </summary>
internal static class BackendLog
{
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LumiRGB", "lumirgb.log");

    public static void Info(string message) => Write("INFO ", message);

    public static void Warn(string message) => Write("WARN ", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", message + (ex != null ? " :: " + ex.GetType().Name + ": " + ex.Message : ""));

    private static void Write(string level, string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"{DateTime.Now:MM-dd HH:mm:ss.fff} {level} {message}{Environment.NewLine}");
        }
        catch { /* logging must never break the app */ }
    }
}