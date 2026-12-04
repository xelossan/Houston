using System.Text.Json;

namespace Houston.Core;

public sealed class HoustonSettings {
    /// <summary>Per additional instance, keyed by the lower-case file name of its configuration.</summary>
    public Dictionary<string, InstanceSettings> Instances { get; set; } = [];

    public static string KeyOf(string configPath) => Path.GetFileName(configPath).ToLowerInvariant();
}

public sealed class InstanceSettings {
    /// <summary>Start the instance whenever Houston starts.</summary>
    public bool AutoStart { get; set; }
}

public sealed class SettingsStore(string path) {
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public string Path { get; } = path;

    public bool Exists => File.Exists(Path);

    /// <summary>Loads the settings. An unreadable file is set aside as *.broken rather than overwritten.</summary>
    public HoustonSettings Load()
    {
        if (!File.Exists(Path)) return new HoustonSettings();

        try {
            var settings = JsonSerializer.Deserialize<HoustonSettings>(File.ReadAllText(Path), Options) ?? new HoustonSettings();
            settings.Instances = (settings.Instances ?? [])
                .Where(p => p.Value != null)
                .GroupBy(p => p.Key.ToLowerInvariant())
                .ToDictionary(g => g.Key, g => g.First().Value);
            return settings;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) {
            try {
                File.Copy(Path, Path + ".broken", overwrite: true);
            }
            catch (Exception) {
                // nothing more we can do; start with fresh settings
            }

            return new HoustonSettings();
        }
    }

    public void Save(HoustonSettings settings)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);

        // write-then-rename so a crash mid-write cannot leave a truncated file behind
        var temp = Path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, Options));
        File.Move(temp, Path, overwrite: true);
    }
}
