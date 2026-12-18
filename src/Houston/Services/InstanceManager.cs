using System.IO;
using System.Net;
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

internal enum UsbState {
    /// <summary>Plugged in, and the device answers.</summary>
    Connected,

    /// <summary>Not plugged in, or USB tethering is off.</summary>
    Unplugged,

    /// <summary>Plugged in, but the device does not answer.</summary>
    NotAnswering,

    /// <summary>Finding out which network the device uses now.</summary>
    Checking
}

/// <summary>How an instance reached only through a device's USB tethering is doing.</summary>
internal sealed record UsbLinkStatus(string AdapterName, string Address, UsbState State);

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

    /// <summary>The USB tethering this instance alone is reached through, or null when through any network.</summary>
    public UsbLinkStatus? Usb { get; set; }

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
    private readonly DispatcherTimer _usbTimer;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly List<Instance> _instances = [];
    private readonly HashSet<int> _reportedUnknown = [];
    private ServiceController? _service;

    // per instance key: the firewall state last set ("" for open), so that it is set only on a change
    private readonly Dictionary<string, string> _firewall = [];

    // per USB adapter key
    private readonly Dictionary<string, UsbState> _usbStates = [];
    private readonly Dictionary<string, DateTime> _usbSilentSince = [];
    private readonly Dictionary<string, DateTime> _usbRelearned = [];
    private readonly Dictionary<string, string> _usbErrors = [];
    private bool _usbChecking;
    private bool _usbCheckAgain;

    /// <summary>
    /// How long a plugged-in device may not answer before Houston looks for its network anew. Counted
    /// in time, not in checks: a change of address brings several checks within a few seconds.
    /// </summary>
    private static readonly TimeSpan UsbSilenceBeforeRelearn = TimeSpan.FromSeconds(45);

    private static readonly TimeSpan UsbRelearnInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan UsbLeaseTimeout = TimeSpan.FromSeconds(20);

    public InstanceManager()
    {
        Apollo = ApolloInstall.Detect();
        IsFirstRun = !_store.Exists;
        Settings = _store.Load();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _timer.Tick += (_, _) => Scan();

        _usbTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _usbTimer.Tick += (_, _) => _ = CheckUsb();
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
        _usbTimer.Start();
        _ = CheckUsb();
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
        Settings.For(instance.Key).AutoStart = autoStart;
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
        foreach (var unused in Settings.DropUnusedUsbAdapters()) await ReleaseUsb(unused);
        Save();
        try {
            Firewall.Lift(instance.FileName);
        }
        catch (Exception e) {
            Log.Write($"Removing the firewall rules of {instance.FileName} failed", e);
        }

        _firewall.Remove(instance.Key);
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
        ApplyFirewall();
        UpdateUsb();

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

    // USB tethering

    /// <summary>The USB tethering adapters present now.</summary>
    public List<UsbAdapter> UsbAdapters() => UsbNetwork.Adapters();

    /// <summary>The USB tethering an instance is reached through, as set, or null.</summary>
    public UsbAdapterSettings? UsbOf(Instance instance) => Settings.UsbOf(instance.Key);

    /// <summary>The USB adapters set for some instance.</summary>
    public IReadOnlyCollection<UsbAdapterSettings> PinnedUsbAdapters => Settings.UsbAdapters.Values;

    /// <summary>The instances reached through a USB adapter.</summary>
    public IEnumerable<Instance> UsingUsb(string adapterId) =>
        _instances.Where(i => Settings.UsbOf(i.Key) is { } usb && string.Equals(usb.Id, adapterId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Makes an instance reachable only through a device's USB tethering, or through any network
    /// again (<paramref name="adapter"/> null). The PC keeps the address the device gave it on that
    /// adapter, and the firewall closes the instance's ports on every other address.
    /// </summary>
    public async Task SetUsb(Instance instance, UsbAdapter? adapter)
    {
        if (adapter != null) {
            var key = HoustonSettings.AdapterKey(adapter.Id);
            if (!Settings.UsbAdapters.ContainsKey(key)) {
                var pinned = await PinNew(adapter);
                Settings.UsbAdapters[key] = pinned;
                _usbStates[key] = UsbState.Connected;
                Log.Write($"{adapter.Name}: this PC keeps the address {pinned.Address} on it (the device is at {pinned.Device})");
            }

            Settings.For(instance.Key).UsbAdapter = key;
            Log.Write($"{instance.Name}: reached only through USB, at {Settings.UsbAdapters[key].Address}");
        }
        else if (Settings.Instances.TryGetValue(instance.Key, out var settings) && settings.UsbAdapter != null) {
            settings.UsbAdapter = null;
            Log.Write($"{instance.Name}: reached through any network again");
        }

        foreach (var unused in Settings.DropUnusedUsbAdapters()) await ReleaseUsb(unused);
        Save();

        ApplyFirewall();
        UpdateUsb();
        Changed?.Invoke();
        _ = CheckUsb();
    }

    /// <summary>Fixes the address a device gave this PC on its USB tethering.</summary>
    private static async Task<UsbAdapterSettings> PinNew(UsbAdapter adapter)
    {
        var leased = adapter.Dhcp ? adapter : null;
        if (leased is not { Address: not null, Device: not null }) {
            // set by hand before, or no address yet: ask the device for one, but keep an address
            // set by hand if it is on the device's network (it may be the one entered in Artemis)
            leased = await UsbNetwork.Relearn(adapter.Id, UsbLeaseTimeout);
        }

        if (leased is not { Address: { } leasedAddress, Device: { } device }) {
            if (!adapter.Dhcp && adapter.Address != null && UsbNetwork.Find(adapter.Id) is { } again) {
                await Task.Run(() => UsbNetwork.Pin(again, adapter.Address.ToString(), adapter.PrefixLength));
            }

            throw new InvalidOperationException($"The device has not given this PC an address on {adapter.Name}. " +
                                                "Turn on USB tethering on it, wait a moment and try again.");
        }

        var address = !adapter.Dhcp && adapter.Address != null && UsbLink.SameNetwork(adapter.Address, leasedAddress, leased.PrefixLength)
            ? adapter.Address
            : leasedAddress;

        var pinned = new UsbAdapterSettings {
            Id = HoustonSettings.AdapterKey(adapter.Id),
            Name = adapter.Name,
            Address = address.ToString(),
            PrefixLength = leased.PrefixLength,
            Device = device.ToString()
        };
        await Task.Run(() => UsbNetwork.Pin(leased, pinned.Address, pinned.PrefixLength));
        return pinned;
    }

    private static async Task ReleaseUsb(UsbAdapterSettings adapter)
    {
        try {
            await Task.Run(() => UsbNetwork.Unpin(adapter.Id));
            Log.Write($"{adapter.Name}: takes its address from the device again");
        }
        catch (Exception e) {
            Log.Write($"{adapter.Name}: letting it take its address from the device again failed", e);
        }
    }

    /// <summary>Sets the firewall rules of the instances whose USB setting or port changed.</summary>
    private void ApplyFirewall()
    {
        foreach (var instance in _instances) {
            var usb = Settings.UsbOf(instance.Key);
            var wanted = usb == null ? "" : $"{instance.Port}|{usb.Address}";
            if (_firewall.TryGetValue(instance.Key, out var applied) && applied == wanted) continue;

            // set even when it fails, so that it is not tried every scan; tried again on the next change
            _firewall[instance.Key] = wanted;
            try {
                if (usb == null) {
                    Firewall.Lift(instance.FileName);
                }
                else {
                    Firewall.Restrict(instance.FileName, instance.Name, instance.Port, IPAddress.Parse(usb.Address));
                    Log.Write($"{instance.Name}: ports {UsbLink.PortRange(instance.Port)} closed on every address but {usb.Address}");
                }
            }
            catch (Exception e) {
                Log.Write($"{instance.Name}: setting the firewall failed", e);
                if (usb != null) instance.Problem = $"The firewall could not be set, so devices may still reach this instance over Wi-Fi: {e.Message}";
            }
        }
    }

    private void UpdateUsb()
    {
        foreach (var instance in _instances) {
            instance.Usb = Settings.UsbOf(instance.Key) is { } usb
                ? new UsbLinkStatus(usb.Name, usb.Address, _usbStates.GetValueOrDefault(usb.Id, UsbState.Unplugged))
                : null;
        }
    }

    /// <summary>
    /// Looks at every USB adapter set for an instance: whether it is plugged in, still has its
    /// address, and whether the device answers. A device that stops answering may have moved its
    /// tethering to another network (Android picks one when tethering is turned on); Houston then
    /// lets the adapter ask the device for an address, to learn it.
    /// </summary>
    private async Task CheckUsb()
    {
        if (_usbChecking) {
            _usbCheckAgain = true;
            return;
        }

        if (Settings.UsbAdapters.Count == 0) return;

        _usbChecking = true;
        try {
            do {
                _usbCheckAgain = false;
                var present = await Task.Run(UsbNetwork.Adapters);
                foreach (var pinned in Settings.UsbAdapters.Values.ToList()) {
                    try {
                        await CheckUsb(pinned, present.FirstOrDefault(a => HoustonSettings.AdapterKey(a.Id) == pinned.Id));
                        _usbErrors.Remove(pinned.Id);
                    }
                    catch (Exception e) {
                        // logged once until it changes, as this runs every few seconds
                        if (!_usbErrors.TryGetValue(pinned.Id, out var last) || last != e.Message) Log.Write($"{pinned.Name}: checking USB tethering failed", e);
                        _usbErrors[pinned.Id] = e.Message;
                    }
                }
            } while (_usbCheckAgain);
        }
        finally {
            _usbChecking = false;
            UpdateUsb();
            Changed?.Invoke();
        }
    }

    private async Task CheckUsb(UsbAdapterSettings pinned, UsbAdapter? adapter)
    {
        var id = pinned.Id;
        if (adapter is not { Up: true }) {
            _usbStates[id] = UsbState.Unplugged;
            _usbSilentSince.Remove(id);
            return;
        }

        if (adapter.Index == null) {
            // only just plugged in: Windows has not bound IPv4 to it yet, nor applied its fixed address
            _usbStates[id] = UsbState.Checking;
            return;
        }

        if (adapter.Dhcp) {
            // Windows took the address from the device again; keep ours if the network is the same
            if (adapter.Address == null || adapter.Device == null) {
                _usbStates[id] = UsbState.Checking;
                return;
            }

            await Settle(pinned, adapter);
            return;
        }

        if (adapter.Address?.ToString() != pinned.Address) {
            Log.Write($"{pinned.Name}: had the address {adapter.Address?.ToString() ?? "none"}; setting {pinned.Address} again");
            await Task.Run(() => UsbNetwork.Pin(adapter, pinned.Address, pinned.PrefixLength));
            return;
        }

        if (await UsbNetwork.Answers(pinned.Device)) {
            _usbStates[id] = UsbState.Connected;
            _usbSilentSince.Remove(id);
            return;
        }

        var now = DateTime.UtcNow;
        if (!_usbSilentSince.TryGetValue(id, out var silentSince)) _usbSilentSince[id] = silentSince = now;
        _usbStates[id] = UsbState.NotAnswering;
        if (now - silentSince < UsbSilenceBeforeRelearn) return;
        if (_usbRelearned.TryGetValue(id, out var last) && DateTime.UtcNow - last < UsbRelearnInterval) return;

        _usbRelearned[id] = DateTime.UtcNow;
        _usbStates[id] = UsbState.Checking;
        UpdateUsb();
        Changed?.Invoke();
        Log.Write($"{pinned.Name}: the device does not answer at {pinned.Device}; asking it for an address to learn its network");

        var leased = await UsbNetwork.Relearn(id, UsbLeaseTimeout);
        if (leased?.Address != null && leased.Device != null) {
            await Settle(pinned, leased);
            return;
        }

        Log.Write($"{pinned.Name}: the device gave no address; keeping {pinned.Address}");
        if (UsbNetwork.Find(id) is { } again) await Task.Run(() => UsbNetwork.Pin(again, pinned.Address, pinned.PrefixLength));
        _usbStates[id] = UsbState.NotAnswering;
    }

    /// <summary>
    /// The adapter got an address from the device: fixes the address Houston keeps if it is on the
    /// same network, or else the new one, and tells the instances using it.
    /// </summary>
    private async Task Settle(UsbAdapterSettings pinned, UsbAdapter leased)
    {
        pinned.Name = leased.Name;
        pinned.Device = leased.Device!.ToString();
        if (!UsbLink.SameNetwork(IPAddress.Parse(pinned.Address), leased.Address!, leased.PrefixLength)) {
            Log.Write($"{pinned.Name}: the device moved its USB network; this PC is now at {leased.Address} instead of {pinned.Address}");
            pinned.Address = leased.Address!.ToString();
            pinned.PrefixLength = leased.PrefixLength;
            foreach (var instance in UsingUsb(pinned.Id)) {
                instance.Problem = $"The device moved its USB network: in Artemis, add this PC again as {Network.WithPort(pinned.Address, instance.Port)}.";
            }
        }

        await Task.Run(() => UsbNetwork.Pin(leased, pinned.Address, pinned.PrefixLength));
        _usbStates[pinned.Id] = UsbState.Connected;
        _usbSilentSince.Remove(pinned.Id);
        Save();
        ApplyFirewall();
    }

    private void OnNetworkChanged(object? sender, EventArgs e) =>
        _dispatcher.BeginInvoke(() => {
            LanAddress = Network.LanAddress();
            Changed?.Invoke();
            _ = CheckUsb();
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
        _usbTimer.Stop();
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        foreach (var instance in _instances) Untrack(instance);
        _service?.Dispose();
    }
}
