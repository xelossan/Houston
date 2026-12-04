using System.Diagnostics;
using System.Windows;
using Houston.Native;
using Houston.Services;

namespace Houston;

public partial class App : Application {
    private const string InstanceName = "Houston.SingleInstance";

    private Mutex? _mutex;
    private WaitHandle? _showEvent;
    private InstanceManager? _manager;
    private TrayIcon? _tray;
    private MainWindow? _window;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mutex = new Mutex(initiallyOwned: true, InstanceName, out var isFirstInstance);
        if (!isFirstInstance) {
            // already running: ask that one to show its window instead
            ShowSignal.TrySignal();
            _mutex = null;
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) => {
            Log.Write("Unhandled exception", args.Exception);
            MessageBox.Show(args.Exception.Message, "Houston", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        // reading Apollo's command lines and borrowing winlogon's token need it
        try {
            Process.EnterDebugMode();
        }
        catch (Exception ex) {
            Log.Write("Enabling the debug privilege failed", ex);
        }

        _manager = new InstanceManager();
        try {
            // the task lets Houston start elevated without a prompt; it starts at logon unless turned off
            if (_manager.IsFirstRun) Autostart.Register(atLogon: true);
            else Autostart.PointHere();
        }
        catch (Exception ex) {
            Log.Write("Registering Houston's scheduled task failed", ex);
        }

        _manager.Start();
        _tray = new TrayIcon(_manager, ShowWindow, Shutdown);

        try {
            _showEvent = ShowSignal.Create();
            var showEvent = _showEvent;
            new Thread(() => {
                try {
                    while (showEvent.WaitOne()) Dispatcher.BeginInvoke(ShowWindow);
                }
                catch (ObjectDisposedException) {
                    // shutting down
                }
            }) { IsBackground = true, Name = "Houston activation" }.Start();
        }
        catch (Exception ex) {
            // opening Houston again will not bring this window up, but everything else works
            Log.Write("Creating the show-window event failed", ex);
        }

        // started at logon: stay in the tray, unless this is the first run
        if (!e.Args.Contains("--tray") || _manager.IsFirstRun) ShowWindow();
    }

    private void ShowWindow()
    {
        if (_manager == null) return;

        if (_window == null) {
            _window = new MainWindow(_manager);
            _window.Closed += (_, _) => _window = null;
        }

        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _manager?.Dispose();
        _showEvent?.Dispose();
        _mutex?.ReleaseMutex();
        base.OnExit(e);
    }
}
