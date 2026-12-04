using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Houston.Core;
using Houston.Services;
using Microsoft.Win32.SafeHandles;
using static Houston.Native.NativeMethods;

namespace Houston.Native;

internal sealed record StartedProcess(int Pid, SafeProcessHandle Handle, bool AsSystem);

/// <summary>
/// Starts Apollo as SYSTEM in the user's session, as Apollo's own service does, so that it can
/// capture the secure desktop (UAC prompts, the lock screen) and type into it. An elevated process
/// may borrow the token of its session's winlogon.exe for that; no service or helper tool is needed.
/// </summary>
internal static class SystemLauncher {
    /// <summary>Houston started with this argument and a process id asks that Apollo process to quit.</summary>
    public const string CloseArgument = "--close-apollo";

    /// <summary>The hidden window through which Apollo hears that the session ends.</summary>
    private const string ApolloWindowClass = "SunshineSessionMonitorClass";

    /// <summary>Starts a process as SYSTEM, or failing that with Houston's own (administrator) rights.</summary>
    public static StartedProcess Start(string exe, string arguments, string directory)
    {
        try {
            return StartAsSystem(exe, arguments, directory);
        }
        catch (Exception e) {
            Log.Write("Starting as SYSTEM failed; starting as administrator instead", e);
        }

        using var process = Process.Start(new ProcessStartInfo(exe, arguments) {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("The process did not start.");

        var handle = OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_TERMINATE, false, process.Id);
        if (handle.IsInvalid) throw new Win32Exception();
        return new StartedProcess(process.Id, handle, AsSystem: false);
    }

    public static StartedProcess StartAsSystem(string exe, string arguments, string directory)
    {
        using var token = SystemToken();

        if (!CreateEnvironmentBlock(out var environment, token, false)) throw new Win32Exception();
        try {
            // CreateProcessWithTokenW always gives a console program a new console: this keeps it hidden
            var startup = new STARTUPINFO {
                cb = Marshal.SizeOf<STARTUPINFO>(),
                lpDesktop = @"winsta0\default",
                dwFlags = STARTF_USESHOWWINDOW,
                wShowWindow = SW_HIDE
            };

            var text = $"{CommandLine.Quote(exe)} {arguments}";
            var commandLine = new StringBuilder(text, text.Length + 1);
            if (!CreateProcessWithTokenW(token, 0, exe, commandLine, CREATE_UNICODE_ENVIRONMENT, environment, directory, ref startup, out var info)) {
                throw new Win32Exception();
            }

            CloseHandle(info.hThread);
            return new StartedProcess(info.dwProcessId, new SafeProcessHandle(info.hProcess, ownsHandle: true), AsSystem: true);
        }
        finally {
            DestroyEnvironmentBlock(environment);
        }
    }

    /// <summary>A primary SYSTEM token in Houston's own session, copied from that session's winlogon.exe.</summary>
    private static SafeAccessTokenHandle SystemToken()
    {
        int session;
        using (var self = Process.GetCurrentProcess()) session = self.SessionId;

        Exception? failure = null;
        foreach (var winlogon in Process.GetProcessesByName("winlogon")) {
            using (winlogon) {
                if (winlogon.SessionId != session) continue;

                using var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, winlogon.Id);
                if (process.IsInvalid) {
                    failure = new Win32Exception();
                    continue;
                }

                if (!OpenProcessToken(process, TOKEN_DUPLICATE | TOKEN_QUERY, out var token)) {
                    failure = new Win32Exception();
                    continue;
                }

                using (token) {
                    if (DuplicateTokenEx(token, TOKEN_ALL_ACCESS, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out var primary)) return primary;
                    failure = new Win32Exception();
                }
            }
        }

        throw failure ?? new InvalidOperationException("The winlogon.exe of this session was not found.");
    }

    /// <summary>
    /// Asks an Apollo process to quit and waits for it, and ends it forcibly if it does not.
    /// Apollo quits cleanly, removing its virtual display, when its hidden session window receives
    /// WM_ENDSESSION. Windows does not let an administrator post to a window of a SYSTEM process,
    /// so the message is posted by a copy of Houston started as SYSTEM.
    /// </summary>
    public static void Close(int pid)
    {
        using var process = OpenProcess(SYNCHRONIZE | PROCESS_TERMINATE | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process.IsInvalid) return; // already gone

        var asked = false;
        try {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Unknown executable path.");
            var helper = StartAsSystem(exe, $"{CloseArgument} {pid}", Path.GetDirectoryName(exe)!);
            using (helper.Handle) {
                asked = WaitForSingleObject(helper.Handle, 10_000) == WAIT_OBJECT_0 && GetExitCodeProcess(helper.Handle, out var code) && code == 0;
            }
        }
        catch (Exception e) {
            Log.Write($"Asking Apollo (PID {pid}) to quit through a SYSTEM helper failed", e);
        }

        // an Apollo started with administrator rights only can be asked directly
        if (!asked) asked = PostQuit(pid);

        if (asked && WaitForSingleObject(process, 20_000) == WAIT_OBJECT_0) return;

        Log.Write(asked ? $"Apollo (PID {pid}) did not quit in time; ending it" : $"Apollo (PID {pid}) could not be asked to quit; ending it");
        TerminateProcess(process, 1);
        WaitForSingleObject(process, 5_000);
    }

    /// <summary>Posts WM_ENDSESSION to the hidden window of an Apollo process. Returns whether there was one.</summary>
    public static bool PostQuit(int pid)
    {
        var posted = false;
        var name = new StringBuilder(64);
        EnumWindows((hwnd, _) => {
            GetWindowThreadProcessId(hwnd, out var owner);
            if (owner != pid) return true;

            name.Clear();
            GetClassName(hwnd, name, name.Capacity);
            if (name.ToString() == ApolloWindowClass) posted |= PostMessage(hwnd, WM_ENDSESSION, 1, IntPtr.Zero);
            return true;
        }, IntPtr.Zero);
        return posted;
    }
}
