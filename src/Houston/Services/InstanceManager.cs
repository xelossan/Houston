using System.IO;
using System.Net.NetworkInformation;
using System.ServiceProcess;
using System.Windows.Threading;
using Houston.Core;
using Houston.Native;
using Microsoft.Win32.SafeHandles;

namespace Houston.Services;

internal enum InstanceStatus {
    Stopped,
    Starting,
    Running,
    Stopping
}

/// <summary>An Apollo instance: the main one, run by Apollo's own service, or an additional one, run by Houston.</summary>
internal sealed class Instance(string key, bool isService, string configPath) {
    public string Key { get; } = key;
    public bool IsService { get; } = isService;
    public string ConfigPath { get; } = configPath;
    public string FileName => Path.GetFileName(ConfigPath);

    /// <summary>Apollo's sunshine_name: what Artemis and Moonlight call the host.</summary>
    public string Name { get; set; } = "";

    public int Port { get; set; } = Ports.Default;
    public InstanceStatus Status { get; set; }

    /// <summary>Something the user should know, shown with the instance; null when all is well.</summary>
    public string? Problem { get; set; }

    public int? Pid { get; set; }
    public DateTime? RunningSince { get; set; }
    public bool AutoStart { get; set; }

    /// <summary>Started with administrator rights only, because starting it as SYSTEM failed.</summary>
    public bool AsAdministrator { get; set; }

    /// <summary>The main instance only: whether Apollo's service is installed, and whether it starts with Windows.</summary>
    public bool ServiceMissing { get; set; }

    public bool ServiceAutomatic { get; set; }

    /// <summary>A start or stop is under way.</summary>
    public bool Busy { get; set; }

    public bool IsUp => Status is InstanceStatus.Running or InstanceStatus.Starting;
    /// <summary>The web UI, at a host name of this instance's own (see <see cref="InstancePlanner.WebHost"/>).</summary>
    public string WebAddress => $"https://{InstancePlanner.WebHost(IsService, FileName, Port)}:{Port + 1}";

    internal Supervisor Supervisor { get; } = new();
    internal SafeProcessHandle? Handle { get; set; }
    internal bool Stopping { get; set; }
}

/// <summary>
/// Keeps the list of Apollo instances in step with Apollo's config folder and the running
/// processes, and starts, stops and watches the additional ones. Lives on the UI thread.
/// </summary>
internal sealed class InstanceManager : IDisposable {
    /// <summary>The version of the running build, without the commit suffix the SDK appends.</summary>
    public static readonly string Version =
        (System.Reflection.Assembly.GetExecutingAssembly()
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion ?? "").Split('+')[0];

    public static readonly string DataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Houston");

    private const string ServiceKey = "*service";

    private readonly SettingsStore _store = new(Path.Combine(DataDirectory, "settings.json"));
    private readonly DispatcherTimer _timer;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly List<Instance> _instances = [];
    private readonly HashSet<int> _reportedUnknown = [];
    private ServiceController? _service;

    public InstanceManager()
    {
        Apollo = ApolloInstall.Detect();
        IsFirstRun = !_store.Exists;
        Settings = _store.Load();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _timer.Tick += (_, _) => Scan();
    }

    public ApolloInstall Apollo { get; }
    public HoustonSettings Settings { get; }
    public bool IsFirstRun { get; }
    public IReadOnlyList<Instance> Instances => _instances;

    /// <summary>This PC's address on the local network, for adding it in Artemis.</summary>
    public string? LanAddress { get; private set; }

    /// <summary>Raised on the UI thread after anything shown may have changed.</summary>
    public event Action? Changed;

    public void Start()
    {
        if (IsFirstRun) Save();
        Log.Write($"Houston {Version} started; Apollo {Apollo.Version ?? "not found"} at {Apollo.Directory}");

        LanAddress = Network.LanAddress();
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;

        // running instances are taken over first, then those set to start with Houston are started
        Scan();
        foreach (var instance in _instances.Where(i => !i.IsService && i.AutoStart && !i.Supervisor.WantRunning)) instance.Supervisor.RequestStart();
        Scan();

        _timer.Start();
    }

    public void Start(Instance instance)
    {
        if (instance.IsService) {
            _ = ControlService(instance, start: true);
            return;
        }

        instance.Problem = null;
        instance.Supervisor.RequestStart();
        Supervise(instance, DateTime.UtcNow);
        Changed?.Invoke();
    }

    public async Task Stop(Instance instance)
    {
        if (instance.IsService) {
            await ControlService(instance, start: false);
            return;
        }

        instance.Supervisor.RequestStop(DateTime.UtcNow);
        instance.Problem = null;
        if (instance.Pid is not { } pid || instance.Stopping) {
            UpdateStatus(instance);
            Changed?.Invoke();
            return;
        }

        instance.Stopping = true;
        instance.Busy = true;
        UpdateStatus(instance);
        Changed?.Invoke();
        try {
            await Task.Run(() => SystemLauncher.Close(pid));
            Log.Write($"{instance.Name}: stopped Apollo (PID {pid})");
        }
        catch (Exception e) {
            Log.Write($"{instance.Name}: stopping Apollo failed", e);
            instance.Problem = $"Apollo could not be stopped: {e.Message}";
        }
        finally {
            instance.Stopping = false;
            instance.Busy = false;
            Scan();
        }
    }

    public async Task Restart(Instance instance)
    {
        await Stop(instance);
        Start(instance);
    }

    public void StartAll()
    {
        foreach (var instance in _instances.Where(i => !i.IsUp && !i.Busy).ToList()) Start(instance);
    }

    public Task StopAll() => Task.WhenAll(_instances.Where(i => i.IsUp || i.Pid != null).ToList().Select(Stop));

    public void SetAutoStart(Instance instance, bool autoStart)
    {
        if (instance.IsService) return;

        instance.AutoStart = autoStart;
        Settings.Instances[instance.Key] = new InstanceSettings { AutoStart = autoStart };
        Save();
        Changed?.Invoke();
    }

    /// <summary>A name and a port for the next instance.</summary>
    public (string Name, int Port) Suggest()
    {
        var number = InstancePlanner.NextNumber(_instances.Select(i => i.FileName));
        var mainName = _instances.FirstOrDefault(i => i.IsService)?.Name is { Length: > 0 } name ? name : Environment.MachineName;
        var port = InstancePlanner.SuggestPort(number, _instances.Select(i => i.Port).ToList(), Network.PortsFree);
        return ($"{mainName} {number}", port);
    }

    /// <summary>Why a new instance cannot use this port, or null if it can.</summary>
    public string? CheckPort(int port)
    {
        if (!Ports.IsValid(port)) return $"Choose a port between {1024 + Ports.Below} and {65535 - Ports.Above}.";

        if (_instances.FirstOrDefault(i => Ports.Overlap(i.Port, port)) is { } other) {
            return $"Too close to {other.Name} at port {other.Port}: every instance also uses the ports from 5 below to 21 above its own.";
        }

        if (!Network.PortsFree(port)) return $"Another program already uses one of the ports {port - Ports.Below}–{port + Ports.Above}.";

        return null;
    }

    /// <summary>Whether the main instance streams audio; new instances follow it unless told otherwise.</summary>
    public bool MainStreamsAudio => InstancePlanner.StreamsAudio(ReadConf(Apollo.MainConfig) ?? ConfFile.Empty());

    /// <summary>Writes the configuration of a new instance, copied from the main one, and starts it.</summary>
    public Instance Add(string name, int port, bool autoStart, bool streamAudio)
    {
        var number = InstancePlanner.NextNumber(_instances.Select(i => i.FileName));
        var files = InstanceFiles.For(Apollo.ConfigDirectory, number);
        var main = ConfFile.Load(Apollo.MainConfig);
        var mainFiles = MainFiles.Of(main, Apollo.ConfigDirectory);

        // its own copy of the app list, so that each instance can be set up on its own
        var ownApps = File.Exists(mainFiles.Apps);
        if (ownApps) File.Copy(mainFiles.Apps, files.Apps, overwrite: true);
        File.WriteAllText(files.Config, InstancePlanner.CreateConfig(main, name, port, files, mainFiles, ownApps, streamAudio).ToString());

        var key = HoustonSettings.KeyOf(files.Config);
        Settings.Instances[key] = new InstanceSettings { AutoStart = autoStart };
        Save();
        Log.Write($"Created {files.Config} for \"{name}\" at port {port}{(streamAudio ? "" : ", without audio")}");

        Scan();
        var instance = _instances.First(i => i.Key == key);
        Start(instance);
        return instance;
    }

    /// <summary>Stops an additional instance and deletes its configuration, app list, state (pairings) and log.</summary>
    public async Task Remove(Instance instance)
    {
        if (instance.IsService) return;

        await Stop(instance);

        var conf = ReadConf(instance.ConfigPath) ?? ConfFile.Empty();
        var mainFiles = MainFiles.Of(ConfFile.Load(Apollo.MainConfig), Apollo.ConfigDirectory);
        var keep = mainFiles.All.Append(Apollo.MainConfig).Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folder = Path.GetFullPath(Apollo.ConfigDirectory).TrimEnd('\\') + '\\';

        var own = new[] { "file_state", "file_apps", "log_path" }
            .Select(key => InstancePlanner.Resolve(Apollo.ConfigDirectory, conf.Get(key)))
            .Prepend(instance.ConfigPath)
            .OfType<string>()
            .Select(Path.GetFullPath);

        foreach (var file in own) {
            // never anything of the main instance, nor anything outside Apollo's config folder
            if (keep.Contains(file) || !file.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) continue;

            try {
                if (File.Exists(file)) File.Delete(file);
            }
            catch (Exception e) {
                Log.Write($"Deleting {file} failed", e);
            }
        }

        Settings.Instances.Remove(instance.Key);
        Save();
        Log.Write($"Removed the instance {instance.Name} ({instance.FileName})");

        Untrack(instance);
        _instances.Remove(instance);
        Scan();
    }

    public string LogPath(Instance instance)
    {
        var conf = ReadConf(instance.ConfigPath) ?? ConfFile.Empty();
        if (instance.IsService) return MainFiles.Of(conf, Apollo.ConfigDirectory).Log;

        return InstancePlanner.Resolve(Apollo.ConfigDirectory, conf.Get("log_path"))
               ?? MainFiles.Of(ReadConf(Apollo.MainConfig) ?? ConfFile.Empty(), Apollo.ConfigDirectory).Log;
    }

    private void Scan()
    {
        if (!Apollo.Exists) {
            Changed?.Invoke();
            return;
        }

        SyncInstances();

        List<ApolloProcess> processes;
        try {
            processes = ProcessScanner.Scan(Apollo.Exe, Apollo.Directory);
        }
        catch (Exception e) {
            Log.Write("Listing Apollo processes failed", e);
            processes = [];
        }

        foreach (var unknown in processes.Where(p => !p.Known && _reportedUnknown.Add(p.Pid))) {
            Log.Write($"Could not tell which instance Apollo process {unknown.Pid} is");
        }

        var now = DateTime.UtcNow;
        foreach (var instance in _instances) {
            Observe(instance, processes.FirstOrDefault(p => p.Known && Matches(instance, p.ConfigPath)), now);

            if (instance.IsService) UpdateService(instance);
            else Supervise(instance, now);
        }

        Changed?.Invoke();
    }

    private static bool Matches(Instance instance, string? configPath) =>
        configPath == null ? instance.IsService : string.Equals(Path.GetFullPath(configPath), Path.GetFullPath(instance.ConfigPath), StringComparison.OrdinalIgnoreCase);

    private void Observe(Instance instance, ApolloProcess? process, DateTime now)
    {
        if (process != null) {
            // a new process id while running: Apollo restarted itself
            if (instance.Pid != process.Pid) Track(instance, process.Pid, null);
            return;
        }

        if (instance.Pid is not { } pid) return;

        var code = ProcessScanner.ExitCode(instance.Handle);
        Log.Write($"{instance.Name}: Apollo (PID {pid}) exited{(code is { } c ? $" with code {c} (0x{c:X8})" : "")}");
        Untrack(instance);
        instance.Supervisor.OnExited(code, now);
    }

    private static void Track(Instance instance, int pid, SafeProcessHandle? handle)
    {
        if (instance.Pid == pid) {
            handle?.Dispose();
            return;
        }

        Untrack(instance);
        instance.Pid = pid;
        instance.Handle = handle ?? ProcessScanner.Open(pid);
        instance.RunningSince = ProcessScanner.StartTime(instance.Handle) ?? DateTime.Now;
    }

    private static void Untrack(Instance instance)
    {
        instance.Handle?.Dispose();
        instance.Handle = null;
        instance.Pid = null;
        instance.RunningSince = null;
    }

    private void Supervise(Instance instance, DateTime now)
    {
        if (!instance.Busy) {
            switch (instance.Supervisor.Tick(now, instance.Pid != null)) {
                case SupervisorAction.Start:
                    _ = Launch(instance);
                    break;

                case SupervisorAction.QuitOnItsOwn:
                    instance.Problem = "Apollo quit on its own (from its tray icon?), so Houston did not start it again.";
                    Log.Write($"{instance.Name}: Apollo quit on its own; left stopped");
                    break;

                case SupervisorAction.GaveUp:
                    instance.Problem = "Apollo keeps stopping, so Houston stopped restarting it. Its log may say why.";
                    Log.Write($"{instance.Name}: Apollo keeps stopping; gave up restarting it");
                    break;
            }
        }

        UpdateStatus(instance);
    }

    private static void UpdateStatus(Instance instance)
    {
        if (instance.IsService) return;

        instance.Status = instance.Stopping ? InstanceStatus.Stopping
            : instance.Pid != null ? InstanceStatus.Running
            : instance.Busy || instance.Supervisor.WantRunning ? InstanceStatus.Starting
            : InstanceStatus.Stopped;
    }

    private async Task Launch(Instance instance)
    {
        instance.Busy = true;
        instance.Problem = null;
        instance.Supervisor.OnStarted(DateTime.UtcNow);
        UpdateStatus(instance);

        var exe = Apollo.Exe;
        var arguments = CommandLine.Quote(instance.ConfigPath);
        var directory = Apollo.Directory;
        try {
            var started = await Task.Run(() => SystemLauncher.Start(exe, arguments, directory));
            Track(instance, started.Pid, started.Handle);
            instance.AsAdministrator = !started.AsSystem;
            Log.Write($"{instance.Name}: started Apollo (PID {started.Pid}) as {(started.AsSystem ? "SYSTEM" : "administrator")}");
        }
        catch (Exception e) {
            Log.Write($"{instance.Name}: starting Apollo failed", e);
            instance.Problem = $"Apollo could not be started: {e.Message}";
        }
        finally {
            instance.Busy = false;
            UpdateStatus(instance);
            Changed?.Invoke();
        }

        // stopped while it was starting
        if (!instance.Supervisor.WantRunning && instance.Pid != null) await Stop(instance);
    }

    private async Task ControlService(Instance instance, bool start)
    {
        if (instance.Busy) return;

        instance.Busy = true;
        instance.Problem = null;
        instance.Status = start ? InstanceStatus.Starting : InstanceStatus.Stopping;
        Changed?.Invoke();
        try {
            await Task.Run(() => {
                using var service = new ServiceController(ApolloInstall.ServiceName);
                if (start) {
                    if (service.Status == ServiceControllerStatus.StopPending) service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(40));
                    if (service.Status == ServiceControllerStatus.Stopped) service.Start();
                    service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                }
                else {
                    if (service.Status != ServiceControllerStatus.Stopped) service.Stop();
                    service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(40));
                }
            });
            Log.Write($"{(start ? "Started" : "Stopped")} the Apollo service");
        }
        catch (Exception e) {
            Log.Write($"{(start ? "Starting" : "Stopping")} the Apollo service failed", e);
            instance.Problem = $"The Apollo service could not be {(start ? "started" : "stopped")}: {(e.InnerException ?? e).Message}";
        }
        finally {
            instance.Busy = false;
            Scan();
        }
    }

    private void UpdateService(Instance instance)
    {
        ServiceControllerStatus? status = null;
        try {
            _service ??= new ServiceController(ApolloInstall.ServiceName);
            _service.Refresh();
            status = _service.Status;
            instance.ServiceAutomatic = _service.StartType == ServiceStartMode.Automatic;
            instance.ServiceMissing = false;
        }
        catch (InvalidOperationException) {
            instance.ServiceMissing = true;
            _service?.Dispose();
            _service = null;
        }

        if (instance.Busy) return;

        instance.Status = instance.Pid != null ? InstanceStatus.Running
            // the service is up but Apollo not (yet)
            : status is ServiceControllerStatus.StartPending or ServiceControllerStatus.Running ? InstanceStatus.Starting
            : status is ServiceControllerStatus.StopPending ? InstanceStatus.Stopping
            : InstanceStatus.Stopped;
    }

    /// <summary>Brings the list up to date with Apollo's config folder: sunshine.conf and every sunshine_*.conf.</summary>
    private void SyncInstances()
    {
        var service = _instances.FirstOrDefault(i => i.IsService);
        if (service == null) {
            service = new Instance(ServiceKey, true, Apollo.MainConfig);
            _instances.Insert(0, service);
        }

        if (ReadConf(Apollo.MainConfig) is { } main) {
            service.Name = NameOf(main, Environment.MachineName);
            service.Port = Ports.Parse(main.Get("port")) ?? Ports.Default;
        }

        string[] files;
        try {
            files = Directory.GetFiles(Apollo.ConfigDirectory, "sunshine_*.conf").Where(f => InstancePlanner.IsExtraConfig(Path.GetFileName(f))).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            files = [];
        }

        var configs = files.ToDictionary(HoustonSettings.KeyOf, f => f);

        // a configuration that was deleted: the instance goes once it is no longer running
        foreach (var gone in _instances.Where(i => !i.IsService && !configs.ContainsKey(i.Key) && i.Pid == null && !i.Busy).ToList()) {
            Untrack(gone);
            _instances.Remove(gone);
        }

        foreach (var (key, path) in configs) {
            var instance = _instances.FirstOrDefault(i => i.Key == key);
            if (instance == null) {
                instance = new Instance(key, false, path) { AutoStart = Settings.Instances.TryGetValue(key, out var settings) && settings.AutoStart };
                _instances.Add(instance);
            }

            if (ReadConf(path) is { } conf) {
                instance.Name = NameOf(conf, Path.GetFileNameWithoutExtension(path));
                instance.Port = Ports.Parse(conf.Get("port")) ?? Ports.Default;
            }
        }

        // the main instance first, then in the order they were added
        _instances.Sort((a, b) => a.IsService != b.IsService ? (a.IsService ? -1 : 1)
            : (InstancePlanner.NumberOf(a.FileName) ?? int.MaxValue).CompareTo(InstancePlanner.NumberOf(b.FileName) ?? int.MaxValue) is var byNumber and not 0 ? byNumber
            : string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase));
    }

    private static string NameOf(ConfFile conf, string fallback) => conf.Get("sunshine_name") is { Length: > 0 } name ? name : fallback;

    private static ConfFile? ReadConf(string path)
    {
        try {
            return ConfFile.Load(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            // being written, most likely by Apollo's web UI; read again on the next pass
            return null;
        }
    }

    private void OnNetworkChanged(object? sender, EventArgs e) =>
        _dispatcher.BeginInvoke(() => {
            LanAddress = Network.LanAddress();
            Changed?.Invoke();
        });

    private void Save()
    {
        try {
            _store.Save(Settings);
        }
        catch (Exception e) {
            Log.Write("Saving the settings failed", e);
        }
    }

    /// <summary>Lets go of everything; the instances themselves keep running.</summary>
    public void Dispose()
    {
        _timer.Stop();
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        foreach (var instance in _instances) Untrack(instance);
        _service?.Dispose();
    }
}
