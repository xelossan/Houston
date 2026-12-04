using System.Globalization;
using System.Text.RegularExpressions;

namespace Houston.Core;

/// <summary>The ports an Apollo instance listens on, all derived from its one configured port.</summary>
public static class Ports {
    public const int Default = 47989;

    /// <summary>The distance between the ports of consecutive instances, as in Apollo's wiki.</summary>
    public const int Spacing = 1000;

    /// <summary>HTTPS (pairing) listens 5 below the configured port...</summary>
    public const int Below = 5;

    /// <summary>...and RTSP 21 above it.</summary>
    public const int Above = 21;

    public static bool Overlap(int a, int b) => Math.Abs(a - b) <= Below + Above;

    public static bool IsValid(int port) => port - Below >= 1024 && port + Above <= 65535;

    public static IReadOnlyList<int> Tcp(int port) => [port - 5, port, port + 1, port + 21];

    public static IReadOnlyList<int> Udp(int port) => [port + 9, port + 10, port + 11];

    public static int? Parse(string? value) =>
        int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) && port is > 0 and < 65536 ? port : null;
}

/// <summary>The files of an instance created by Houston, all next to Apollo's own sunshine.conf.</summary>
public sealed record InstanceFiles(string Config, string State, string Log, string Apps) {
    public static InstanceFiles For(string configDirectory, int number) => new(
        Path.Combine(configDirectory, $"sunshine_{number}.conf"),
        Path.Combine(configDirectory, $"sunshine_state_{number}.json"),
        Path.Combine(configDirectory, $"sunshine_{number}.log"),
        Path.Combine(configDirectory, $"apps_{number}.json"));
}

/// <summary>The files of the main instance, resolved the way Apollo resolves them.</summary>
public sealed record MainFiles(string State, string Credentials, string Apps, string Log) {
    public static MainFiles Of(ConfFile main, string configDirectory)
    {
        var state = InstancePlanner.Resolve(configDirectory, main.Get("file_state")) ?? Path.Combine(configDirectory, "sunshine_state.json");
        return new MainFiles(
            state,
            // without a credentials_file of its own Apollo keeps the web UI login in the state file
            InstancePlanner.Resolve(configDirectory, main.Get("credentials_file")) ?? state,
            InstancePlanner.Resolve(configDirectory, main.Get("file_apps")) ?? Path.Combine(configDirectory, "apps.json"),
            InstancePlanner.Resolve(configDirectory, main.Get("log_path")) ?? Path.Combine(configDirectory, "sunshine.log"));
    }

    public IEnumerable<string> All => [State, Credentials, Apps, Log];
}

public static partial class InstancePlanner {
    /// <summary>Keys that tell instances apart; they are never copied from the main configuration.</summary>
    public static readonly IReadOnlyList<string> IdentityKeys = ["sunshine_name", "port", "file_state", "credentials_file", "log_path", "file_apps"];

    [GeneratedRegex(@"^sunshine_(\d+)\.conf$", RegexOptions.IgnoreCase)]
    private static partial Regex NumberedConfig();

    /// <summary>A path from a configuration file: relative ones are relative to Apollo's config folder.</summary>
    public static string? Resolve(string configDirectory, string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Path.GetFullPath(Path.Combine(configDirectory, value.Trim()));

    /// <summary>Whether a file in Apollo's config folder is the configuration of an additional instance.</summary>
    public static bool IsExtraConfig(string fileName) =>
        fileName.StartsWith("sunshine_", StringComparison.OrdinalIgnoreCase) && fileName.EndsWith(".conf", StringComparison.OrdinalIgnoreCase);

    public static int? NumberOf(string fileName)
    {
        var match = NumberedConfig().Match(fileName);
        return match.Success && int.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    /// <summary>
    /// The host name a browser should use for an instance's web UI. Apollo's login cookie belongs to
    /// a host name, whatever the port, so two instances opened at the same host log each other out.
    /// The main instance stays at localhost; every additional one gets a loopback address of its own.
    /// </summary>
    public static string WebHost(bool isMain, string configFileName, int port) =>
        isMain ? "localhost"
        : NumberOf(configFileName) is >= 2 and <= 254 and var number ? $"127.0.0.{number}"
        // configurations not named sunshine_N.conf: a separate range, told apart by their port
        : $"127.0.1.{port / Ports.Spacing % 254 + 1}";

    /// <summary>The lowest instance number from 2 up that no sunshine_N.conf uses yet.</summary>
    public static int NextNumber(IEnumerable<string> configFileNames)
    {
        var used = configFileNames.Select(NumberOf).OfType<int>().ToHashSet();
        var number = 2;
        while (used.Contains(number)) number++;
        return number;
    }

    /// <summary>
    /// A port for instance <paramref name="number"/>: 1000 above the previous instance's by default,
    /// skipping ports whose range overlaps another instance or which <paramref name="isFree"/> rejects.
    /// </summary>
    public static int SuggestPort(int number, IReadOnlyCollection<int> taken, Func<int, bool>? isFree = null)
    {
        bool Fits(int port) => Ports.IsValid(port) && !taken.Any(t => Ports.Overlap(t, port)) && (isFree?.Invoke(port) ?? true);

        var preferred = Ports.Default + (Math.Max(number, 2) - 1) * Ports.Spacing;
        for (var port = preferred; Ports.IsValid(port); port += Ports.Spacing) {
            if (Fits(port)) return port;
        }

        for (var port = Ports.Default + Ports.Spacing; port < preferred; port += Ports.Spacing) {
            if (Fits(port)) return port;
        }

        throw new InvalidOperationException("There is no free port left for another Apollo instance.");
    }

    /// <summary>
    /// The configuration of a new instance: everything from the main one, except what must differ
    /// between instances. The web UI login stays shared with the main instance.
    /// </summary>
    public static ConfFile CreateConfig(ConfFile main, string name, int port, InstanceFiles files, MainFiles mainFiles, bool ownApps, bool streamAudio)
    {
        var conf = ConfFile.Parse(main.ToString());
        foreach (var key in IdentityKeys) conf.Remove(key);

        conf.InsertComment("Apollo instance managed by Houston. Settings were copied from sunshine.conf.");
        conf.Set("sunshine_name", name.Trim());
        conf.Set("port", port.ToString(CultureInfo.InvariantCulture));
        conf.Set("file_state", files.State);
        conf.Set("credentials_file", mainFiles.Credentials);
        conf.Set("log_path", files.Log);
        conf.Set("file_apps", ownApps ? files.Apps : mainFiles.Apps);

        // a screen-only instance leaves Windows' audio alone instead of switching the default output while it streams
        if (streamAudio) conf.Remove("stream_audio");
        else conf.Set("stream_audio", "disabled");

        return conf;
    }

    /// <summary>Whether an instance with this configuration streams audio, which Apollo does unless told not to.</summary>
    public static bool StreamsAudio(ConfFile conf) => !string.Equals(conf.Get("stream_audio")?.Trim(), "disabled", StringComparison.OrdinalIgnoreCase);
}
