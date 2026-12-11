using System.Text.Json;

namespace Houston.Core;

public sealed class HoustonSettings {
    /// <summary>Per instance, keyed by the lower-case file name of its configuration ("*service" for the main one).</summary>
    public Dictionary<string, InstanceSettings> Instances { get; set; } = [];

    /// <summary>USB networks on which the PC keeps a fixed address, keyed by the network adapter's id (a GUID).</summary>
    public Dictionary<string, UsbAdapterSettings> UsbAdapters { get; set; } = [];

    public static string KeyOf(string configPath) => Path.GetFileName(configPath).ToLowerInvariant();

    public static string AdapterKey(string adapterId) => adapterId.ToUpperInvariant();

    /// <summary>The settings of an instance, added if it has none yet.</summary>
    public InstanceSettings For(string key)
    {
        if (!Instances.TryGetValue(key, out var settings)) Instances[key] = settings = new InstanceSettings();
        return settings;
    }

    /// <summary>The USB adapter an instance is reached through, or null.</summary>
    public UsbAdapterSettings? UsbOf(string key) =>
        Instances.TryGetValue(key, out var settings) && settings.UsbAdapter is { } id && UsbAdapters.TryGetValue(AdapterKey(id), out var adapter) ? adapter : null;

    /// <summary>Forgets the USB adapters no instance is reached through any more, and returns them.</summary>
    public List<UsbAdapterSettings> DropUnusedUsbAdapters()
    {
        var used = Instances.Values.Select(i => i.UsbAdapter).OfType<string>().Select(AdapterKey).ToHashSet();
        var unused = UsbAdapters.Where(p => !used.Contains(p.Key)).ToList();
        foreach (var (key, _) in unused) UsbAdapters.Remove(key);
        return unused.Select(p => p.Value).ToList();
    }
}

public sealed class InstanceSettings {
    /// <summary>Start the instance whenever Houston starts.</summary>
    public bool AutoStart { get; set; }

    /// <summary>The id of the USB network adapter this instance alone is reached through, or null for any network.</summary>
    public string? UsbAdapter { get; set; }
}

/// <summary>A device's USB tethering, on which the PC keeps the address the device first gave it.</summary>
public sealed class UsbAdapterSettings {
    public string Id { get; set; } = "";

    /// <summary>The adapter's name in Windows when it was chosen, for showing.</summary>
    public string Name { get; set; } = "";

    /// <summary>This PC's address on the USB network.</summary>
    public string Address { get; set; } = "";

    public int PrefixLength { get; set; } = 24;

    /// <summary>The device's own address on the USB network, which tells whether it still answers.</summary>
    public string Device { get; set; } = "";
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
            settings.UsbAdapters = (settings.UsbAdapters ?? [])
                .Where(p => p.Value != null && p.Key.Length > 0)
                .GroupBy(p => HoustonSettings.AdapterKey(p.Key))
                .ToDictionary(g => g.Key, g => {
                    var adapter = g.First().Value;
                    adapter.Id = g.Key;
                    return adapter;
                });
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
