namespace Houston.Core;

public enum SupervisorAction {
    None,

    /// <summary>Start the instance (again).</summary>
    Start,

    /// <summary>Apollo quit cleanly by itself, most likely from its own tray icon; it stays stopped.</summary>
    QuitOnItsOwn,

    /// <summary>Apollo keeps stopping; it is not started again until the user asks.</summary>
    GaveUp
}

/// <summary>
/// Decides when a managed Apollo instance is started again. Pure logic: the caller reports what it
/// observed and carries out the action <see cref="Tick"/> returns.
/// </summary>
public sealed class Supervisor {
    /// <summary>Apollo's exit code when it is quit from its tray icon while it believes it runs under a service.</summary>
    public const int ShutdownInProgress = 1115;

    public const int MaxStartsInWindow = 4;

    /// <summary>How long a clean exit may take to turn into a new process, as when Apollo restarts itself.</summary>
    public static readonly TimeSpan RespawnGrace = TimeSpan.FromSeconds(8);

    /// <summary>The least time between two starts.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    /// <summary>Starts within this window count towards giving up.</summary>
    public static readonly TimeSpan CrashWindow = TimeSpan.FromMinutes(2);

    /// <summary>How long a process that is being stopped may still be seen without being taken for a new one.</summary>
    public static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(40);

    private readonly List<DateTime> _starts = [];
    private (int? Code, DateTime At)? _exit;
    private DateTime? _stopRequested;

    public bool WantRunning { get; private set; }

    public void RequestStart()
    {
        WantRunning = true;
        _starts.Clear();
        _exit = null;
        _stopRequested = null;
    }

    public void RequestStop(DateTime now)
    {
        WantRunning = false;
        _exit = null;
        _stopRequested = now;
    }

    public void OnStarted(DateTime now) => _starts.Add(now);

    /// <param name="exitCode">null when it could not be read</param>
    public void OnExited(int? exitCode, DateTime now) => _exit = (exitCode, now);

    public SupervisorAction Tick(DateTime now, bool running)
    {
        if (running) {
            _exit = null;

            // started outside Houston, or by Apollo restarting itself: looked after from now on,
            // unless it is the process being stopped right now
            if (!WantRunning && (_stopRequested == null || now - _stopRequested.Value > StopGrace)) {
                WantRunning = true;
                _stopRequested = null;
            }

            return SupervisorAction.None;
        }

        if (!WantRunning) return SupervisorAction.None;

        if (_exit is { Code: 0 or ShutdownInProgress } exit) {
            // a clean exit is either Apollo restarting itself, whose new process comes up within
            // moments, or the user quitting it
            if (now - exit.At < RespawnGrace) return SupervisorAction.None;

            WantRunning = false;
            _exit = null;
            return SupervisorAction.QuitOnItsOwn;
        }

        _starts.RemoveAll(s => now - s > CrashWindow);
        if (_starts.Count >= MaxStartsInWindow) {
            WantRunning = false;
            _exit = null;
            return SupervisorAction.GaveUp;
        }

        if (_starts.Count > 0 && now - _starts[^1] < RetryDelay) return SupervisorAction.None;

        return SupervisorAction.Start;
    }
}
