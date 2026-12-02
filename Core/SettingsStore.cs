using System.Text.Json;
using System.Text.Json.Serialization;

namespace Telemetra.Core;

/// <summary>
/// Persistenza di config.json. Ordine di ricerca: cartella dell'exe (modalità portable),
/// poi %APPDATA%\TelemetraHUD. Scrittura atomica (file .tmp + rename).
/// </summary>
public static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string PathInUse { get; private set; } = "";

    private static IEnumerable<string> Candidates()
    {
        yield return Path.Combine(AppContext.BaseDirectory, "config.json");
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TelemetraHUD", "config.json");
    }

    public static HudSettings Load()
    {
        foreach (var path in Candidates())
        {
            if (!File.Exists(path)) continue;
            try
            {
                var cfg = JsonSerializer.Deserialize<HudSettings>(File.ReadAllText(path), Options);
                if (cfg != null)
                {
                    PathInUse = path;
                    cfg.Normalize();
                    return cfg;
                }
            }
            catch (Exception ex)
            {
                // File corrotto: ne conserviamo una copia e ripartiamo dai default.
                AppLog.Error($"config.json non valido ({path})", ex);
                try { File.Copy(path, path + ".bak", overwrite: true); } catch { /* best effort */ }
                PathInUse = path;
            }
        }

        var fresh = new HudSettings();
        Save(fresh);
        return fresh;
    }

    public static void Save(HudSettings cfg)
    {
        string json = JsonSerializer.Serialize(cfg, Options);
        if (!string.IsNullOrEmpty(PathInUse) && TryWrite(PathInUse, json)) return;
        foreach (var path in Candidates())
        {
            if (TryWrite(path, json)) { PathInUse = path; return; }
        }
        AppLog.Info("Impossibile salvare config.json in qualsiasi percorso.");
    }

    /// <summary>Deep copy tramite round-trip JSON (usata dalla finestra impostazioni).</summary>
    public static HudSettings Clone(HudSettings cfg)
    {
        var copy = JsonSerializer.Deserialize<HudSettings>(JsonSerializer.Serialize(cfg, Options), Options)!;
        copy.Normalize();
        return copy;
    }

    private static bool TryWrite(string path, string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
