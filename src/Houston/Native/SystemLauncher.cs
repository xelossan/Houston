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
/// may start it as a child of its session's winlogon.exe for that; no service or helper tool is needed.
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

    /// <summary>
    /// Starts a process as a child of this session's winlogon.exe, from which it inherits the SYSTEM
    /// token and, unlike from Houston, no job object. Apollo starts the browser and its apps with
    /// CREATE_BREAKAWAY_FROM_JOB, which fails with "access denied" inside a job that does not allow it,
    /// such as the one Task Scheduler runs Houston in, or the one the Secondary Logon service would add.
    /// </summary>
    public static StartedProcess StartAsSystem(string exe, string arguments, string directory)
    {
        using var parent = Winlogon();
        using var token = SystemToken(parent);

        if (!CreateEnvironmentBlock(out var environment, token, false)) throw new Win32Exception();

        var size = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        var attributes = Marshal.AllocHGlobal(size);
        var parentValue = Marshal.AllocHGlobal(IntPtr.Size);
        var initialized = false;
        try {
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size)) throw new Win32Exception();
            initialized = true;

            Marshal.WriteIntPtr(parentValue, parent.DangerousGetHandle());
            if (!UpdateProcThreadAttribute(attributes, 0, PROC_THREAD_ATTRIBUTE_PARENT_PROCESS, parentValue, IntPtr.Size, IntPtr.Zero, IntPtr.Zero)) {
                throw new Win32Exception();
            }

            // a console of its own, hidden: Apollo restarts itself only when it has a console
            var startup = new STARTUPINFOEX {
                StartupInfo = new STARTUPINFO {
                    cb = Marshal.SizeOf<STARTUPINFOEX>(),
                    lpDesktop = @"winsta0\default",
                    dwFlags = STARTF_USESHOWWINDOW,
                    wShowWindow = SW_HIDE
                },
                lpAttributeList = attributes
            };

            var text = $"{CommandLine.Quote(exe)} {arguments}";
            var commandLine = new StringBuilder(text, text.Length + 1);
            if (!CreateProcess(exe, commandLine, IntPtr.Zero, IntPtr.Zero, false, EXTENDED_STARTUPINFO_PRESENT | CREATE_NEW_CONSOLE | CREATE_UNICODE_ENVIRONMENT,
                    environment, directory, ref startup, out var info)) {
                throw new Win32Exception();
            }

            CloseHandle(info.hThread);
            return new StartedProcess(info.dwProcessId, new SafeProcessHandle(info.hProcess, ownsHandle: true), AsSystem: true);
        }
        finally {
            if (initialized) DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(parentValue);
            Marshal.FreeHGlobal(attributes);
            DestroyEnvironmentBlock(environment);
        }
    }

    /// <summary>The winlogon.exe of Houston's own session, opened for starting children of it.</summary>
    private static SafeProcessHandle Winlogon()
    {
        int session;
        using (var self = Process.GetCurrentProcess()) session = self.SessionId;

        Exception? failure = null;
        foreach (var winlogon in Process.GetProcessesByName("winlogon")) {
            using (winlogon) {
                if (winlogon.SessionId != session) continue;

                var process = OpenProcess(PROCESS_CREATE_PROCESS | PROCESS_QUERY_LIMITED_INFORMATION, false, winlogon.Id);
                if (!process.IsInvalid) return process;

                failure = new Win32Exception();
                process.Dispose();
            }
        }

        throw failure ?? new InvalidOperationException("The winlogon.exe of this session was not found.");
    }

    /// <summary>A primary copy of winlogon's SYSTEM token, for SYSTEM's environment variables.</summary>
    private static SafeAccessTokenHandle SystemToken(SafeProcessHandle winlogon)
    {
        if (!OpenProcessToken(winlogon, TOKEN_DUPLICATE | TOKEN_QUERY, out var token)) throw new Win32Exception();

        using (token) {
            if (!DuplicateTokenEx(token, TOKEN_ALL_ACCESS, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out var primary)) throw new Win32Exception();
            return primary;
        }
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
