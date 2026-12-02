namespace Telemetra.Core;

/// <summary>Log minimale su file in %LOCALAPPDATA%\TelemetraHUD (azzerato oltre 1 MB).</summary>
internal static class AppLog
{
    public static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TelemetraHUD");

    private static readonly string FilePath = Path.Combine(Folder, "telemetra.log");
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string context, Exception? ex) => Write("ERR ", $"{context}: {ex}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 1_048_576) fi.Delete();
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Il logging non deve mai far cadere l'app.
        }
    }
}
