using System.Diagnostics;
using Houston.Core;

namespace Houston.Services;

/// <summary>Opens things for the user. Houston runs elevated, which most of them should not.</summary>
internal static class Shell {
    /// <summary>
    /// Opens a web address or a document through Explorer: the running Explorer, which is not
    /// elevated, takes the request over, so the browser does not start with administrator rights.
    /// </summary>
    public static void Open(string target) => Run("explorer.exe", CommandLine.Quote(target));

    public static void ShowInFolder(string path) => Run("explorer.exe", $"/select,{CommandLine.Quote(path)}");

    /// <summary>Opens a text file in Notepad, elevated, so that files under Program Files can be saved.</summary>
    public static void Edit(string path) => Run("notepad.exe", CommandLine.Quote(path));

    private static void Run(string file, string arguments)
    {
        try {
            using var process = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false });
        }
        catch (Exception e) {
            Log.Write($"Running {file} {arguments} failed", e);
        }
    }
}
