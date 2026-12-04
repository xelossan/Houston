using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using Houston.Core;
using Houston.Native;

namespace Houston.Services;

internal static class Elevation {
    public static bool IsElevated {
        get {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>
    /// Houston always runs elevated. Started without elevation, as from the Start menu, it hands
    /// over to a Houston that is already running, or to its scheduled task, which starts it elevated
    /// without asking; only when neither exists does Windows ask for administrator rights.
    /// </summary>
    /// <returns>false if the user declined the prompt</returns>
    public static bool HandOver(string[] args)
    {
        if (ShowSignal.TrySignal()) return true;

        if (Autostart.TaskCommand() is { } command && Autostart.IsThisExe(command) && Autostart.RunTask()) {
            // the task starts Houston in the tray; once it is up, ask it for its window
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < deadline) {
                Thread.Sleep(200);
                if (ShowSignal.TrySignal()) return true;
            }

            Log.Write("Houston started through its task did not answer");
        }

        try {
            using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = string.Join(' ', args.Select(CommandLine.Quote))
            });
            return true;
        }
        catch (Win32Exception) {
            // the user declined the prompt
            return false;
        }
    }
}
