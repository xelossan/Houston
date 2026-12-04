using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Houston.Native;
using WinForms = System.Windows.Forms;

namespace Houston.Services;

/// <summary>
/// The notification-area icon. Only the icon itself comes from WinForms; its menu is a WPF
/// context menu, so it follows the same Fluent theme as the rest of the application.
/// </summary>
internal sealed class TrayIcon : IDisposable {
    private readonly InstanceManager _manager;
    private readonly WinForms.NotifyIcon _icon;
    private readonly ContextMenu _menu;
    private readonly InstancesFlyout _flyout;

    public TrayIcon(InstanceManager manager, Action showWindow, Action exit)
    {
        _manager = manager;

        var open = new MenuItem { Header = "Open Houston", FontWeight = FontWeights.SemiBold };
        open.Click += (_, _) => showWindow();

        var startAll = new MenuItem { Header = "Start all instances" };
        startAll.Click += (_, _) => manager.StartAll();

        var stopAll = new MenuItem { Header = "Stop all instances" };
        stopAll.Click += async (_, _) => await manager.StopAll();

        var quit = new MenuItem { Header = "Exit", ToolTip = "Exits Houston. The instances keep running." };
        quit.Click += (_, _) => exit();

        var version = new MenuItem { Header = $"Version {InstanceManager.Version}", IsEnabled = false };

        _menu = new ContextMenu { Placement = PlacementMode.MousePoint, Items = { open, new Separator(), startAll, stopAll, new Separator(), version, quit } };
        _menu.Opened += (_, _) => {
            // a popup of a background application does not close when the user clicks elsewhere
            // unless its window is the foreground one
            if (PresentationSource.FromVisual(_menu) is HwndSource source) NativeMethods.SetForegroundWindow(source.Handle);
        };

        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Houston.ico"))!.Stream;
        _icon = new WinForms.NotifyIcon {
            Icon = new System.Drawing.Icon(stream, WinForms.SystemInformation.SmallIconSize),
            Visible = true
        };
        _flyout = new InstancesFlyout(manager, showWindow);
        _flyout.WarmUp();

        // a click opens the panel at once, a click while it is open closes it, and a double-click
        // (whose first click briefly opens the panel) opens the window
        _icon.MouseClick += (_, e) => Guard(() => {
            if (e.Button != WinForms.MouseButtons.Left) return;

            if (_flyout.IsOpen) {
                _flyout.Dismiss();
                return;
            }

            // the panel was dismissed by this very click, which was therefore meant to close it
            if (DateTime.UtcNow - InstancesFlyout.LastClosed < TimeSpan.FromMilliseconds(400)) return;

            _flyout.Open();
        });
        _icon.MouseDoubleClick += (_, e) => Guard(() => {
            if (e.Button != WinForms.MouseButtons.Left) return;

            _flyout.Dismiss();
            showWindow();
        });
        _icon.MouseUp += (_, e) => {
            if (e.Button == WinForms.MouseButtons.Right) _menu.IsOpen = true;
        };

        manager.Changed += Update;
        Update();
    }

    /// <summary>
    /// The icon's events arrive through a WinForms window procedure, outside WPF's handler for
    /// unhandled exceptions; one escaping there would bring up the bare .NET crash dialog.
    /// </summary>
    private static void Guard(Action action)
    {
        try {
            action();
        }
        catch (Exception e) {
            Log.Write("Handling a tray icon click failed", e);
        }
    }

    private void Update()
    {
        var instances = _manager.Instances;
        var running = instances.Count(i => i.Status == InstanceStatus.Running);
        var text = instances.Count == 0
            ? "Houston: Apollo not found"
            : $"Houston: {running} of {instances.Count} Apollo instance{(instances.Count == 1 ? "" : "s")} running";

        // the notification area cuts tooltips at 127 characters
        _icon.Text = text.Length > 127 ? text[..127] : text;
    }

    public void Dispose()
    {
        _manager.Changed -= Update;
        _flyout.Close();
        _menu.IsOpen = false;
        _icon.Visible = false;
        _icon.Dispose();
    }
}
