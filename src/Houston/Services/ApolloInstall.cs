using System.Diagnostics;
using System.IO;
using Houston.Core;
using Microsoft.Win32;

namespace Houston.Services;

/// <summary>Where Apollo is installed, found through its Windows service.</summary>
internal sealed class ApolloInstall {
    public const string ServiceName = "ApolloService";

    private ApolloInstall(string directory)
    {
        Directory = directory;
        Exe = Path.Combine(directory, "sunshine.exe");
        ConfigDirectory = Path.Combine(directory, "config");
        MainConfig = Path.Combine(ConfigDirectory, "sunshine.conf");

        try {
            if (File.Exists(Exe)) Version = FileVersionInfo.GetVersionInfo(Exe).ProductVersion;
        }
        catch (Exception) {
            // the version is only shown
        }
    }

    public string Directory { get; }
    public string Exe { get; }
    public string ConfigDirectory { get; }
    public string MainConfig { get; }
    public string? Version { get; }
    public bool Exists => File.Exists(Exe);

    public static ApolloInstall Detect()
    {
        try {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{ServiceName}");
            if (key?.GetValue("ImagePath") is string imagePath && ServiceExe(imagePath) is { } serviceExe) {
                // the service runs <Apollo>\tools\sunshinesvc.exe
                var directory = Path.GetDirectoryName(Path.GetDirectoryName(serviceExe));
                if (directory != null && File.Exists(Path.Combine(directory, "sunshine.exe"))) return new ApolloInstall(directory);
            }
        }
        catch (Exception e) {
            Log.Write("Reading Apollo's service registration failed", e);
        }

        return new ApolloInstall(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Apollo"));
    }

    /// <summary>The executable of a service's ImagePath, which may be quoted or not, and may contain spaces either way.</summary>
    private static string? ServiceExe(string imagePath)
    {
        var path = Environment.ExpandEnvironmentVariables(imagePath.Trim());
        if (path.StartsWith('"')) return CommandLine.Split(path).FirstOrDefault();

        var end = path.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return end < 0 ? null : path[..(end + 4)];
    }
}
