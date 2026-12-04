using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Houston.Core;
using Microsoft.Win32.SafeHandles;
using static Houston.Native.NativeMethods;

namespace Houston.Native;

/// <param name="ConfigPath">the configuration file it was started with; null for the default sunshine.conf</param>
/// <param name="Known">false when its command line could not be read, so which instance it is is unknown</param>
internal sealed record ApolloProcess(int Pid, string? ConfigPath, bool Known);

/// <summary>Finds the running Apollo processes and tells them apart by the configuration file they were started with.</summary>
internal static class ProcessScanner {
    public static List<ApolloProcess> Scan(string apolloExe, string apolloDirectory)
    {
        var found = new List<ApolloProcess>();
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(apolloExe))) {
            using (process) {
                using var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, process.Id);
                if (handle.IsInvalid) {
                    found.Add(new ApolloProcess(process.Id, null, Known: false));
                    continue;
                }

                var image = ImagePath(handle);
                if (image != null && !string.Equals(Path.GetFullPath(image), Path.GetFullPath(apolloExe), StringComparison.OrdinalIgnoreCase)) continue;

                var commandLine = CommandLineOf(handle);
                found.Add(commandLine == null
                    ? new ApolloProcess(process.Id, null, Known: false)
                    : new ApolloProcess(process.Id, CommandLine.ConfigFile(commandLine, apolloDirectory), Known: true));
            }
        }

        return found;
    }

    /// <summary>A handle for watching a process and reading its exit code later, or null if it cannot be opened.</summary>
    public static SafeProcessHandle? Open(int pid)
    {
        var handle = OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (!handle.IsInvalid) return handle;

        handle.Dispose();
        return null;
    }

    public static int? ExitCode(SafeProcessHandle? handle)
    {
        if (handle == null || handle.IsClosed || !GetExitCodeProcess(handle, out var code) || code == STILL_ACTIVE) return null;
        return unchecked((int) code);
    }

    public static DateTime? StartTime(SafeProcessHandle? handle)
    {
        if (handle == null || handle.IsClosed || !GetProcessTimes(handle, out var creation, out _, out _, out _)) return null;
        return DateTime.FromFileTime(creation);
    }

    private static string? ImagePath(SafeProcessHandle handle)
    {
        var size = 1024;
        var name = new StringBuilder(size);
        return QueryFullProcessImageName(handle, 0, name, ref size) ? name.ToString() : null;
    }

    private static string? CommandLineOf(SafeProcessHandle handle)
    {
        NtQueryInformationProcess(handle, ProcessCommandLineInformation, IntPtr.Zero, 0, out var length);
        if (length <= 0) return null;

        var buffer = Marshal.AllocHGlobal(length);
        try {
            if (NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, length, out _) != 0) return null;

            var text = Marshal.PtrToStructure<UNICODE_STRING>(buffer);
            return text.Buffer == IntPtr.Zero ? "" : Marshal.PtrToStringUni(text.Buffer, text.Length / 2);
        }
        finally {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
