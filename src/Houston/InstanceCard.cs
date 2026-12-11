using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using Houston.Core;
using Houston.Services;

namespace Houston;

/// <summary>One Apollo instance in the main window: its state, how to reach it from Artemis, and what can be done with it.</summary>
internal sealed class InstanceCard : Border {
    private readonly Window _owner;
    private readonly InstanceManager _manager;
    private readonly Instance _instance;

    private readonly Ellipse _dot = new() { Width = 10, Height = 10, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _name = new() { FontSize = 16, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _kind = new() { Opacity = 0.6, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TextBlock _state = new() { Opacity = 0.8, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _problem = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Foreground = Ui.ProblemBrush };
    private readonly TextBlock _address = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _usb = new() { Opacity = 0.8, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly CheckBox _autoStart = new() { Content = "Start with Houston", Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _startStop = new() { MinWidth = 80 };
    private readonly Button _restart = new() { Content = "Restart", Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _pair = new() { Content = "Pair", Margin = new Thickness(8, 0, 0, 0), ToolTip = "Opens this instance's PIN page: enter the PIN Artemis shows" };
    private readonly Button _web = new() { Content = "Web UI", Margin = new Thickness(8, 0, 0, 0), ToolTip = "Opens this instance's Apollo settings" };
    private readonly Button _more = Ui.IconButton(Ui.MoreGlyph, "More");
    private string _addressText = "";

    public InstanceCard(Window owner, InstanceManager manager, Instance instance)
    {
        _owner = owner;
        _manager = manager;
        _instance = instance;

        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(16, 14, 16, 14);
        Margin = new Thickness(0, 0, 0, 10);
        SetResourceReference(BorderBrushProperty, "CardStrokeColorDefaultBrush");
        SetResourceReference(BackgroundProperty, "CardBackgroundFillColorDefaultBrush");

        var title = new StackPanel { Orientation = Orientation.Horizontal };
        title.Children.Add(_dot);
        title.Children.Add(_name);
        title.Children.Add(_kind);

        var copy = Ui.IconButton(Ui.CopyGlyph, "Copy the address");
        copy.Margin = new Thickness(8, 0, 0, 0);
        copy.Padding = new Thickness(6, 3, 6, 3);
        copy.Click += (_, _) => {
            try {
                Clipboard.SetText(_addressText);
            }
            catch (Exception e) {
                Log.Write("Copying to the clipboard failed", e);
            }
        };

        var address = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        address.Children.Add(new TextBlock { Text = "In Artemis add ", Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center });
        address.Children.Add(_address);
        address.Children.Add(copy);

        var text = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
        text.Children.Add(title);
        text.Children.Add(_state);
        text.Children.Add(_problem);
        text.Children.Add(address);
        text.Children.Add(_usb);
        if (!instance.IsService) text.Children.Add(_autoStart);

        _more.Margin = new Thickness(8, 0, 0, 0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        buttons.Children.Add(_startStop);
        buttons.Children.Add(_restart);
        buttons.Children.Add(_pair);
        buttons.Children.Add(_web);
        buttons.Children.Add(_more);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(text);
        grid.Children.Add(buttons);
        Child = grid;

        _startStop.Click += async (_, _) => await Guard(async () => {
            if (_instance.IsUp) await _manager.Stop(_instance);
            else _manager.Start(_instance);
        });
        _restart.Click += async (_, _) => await Guard(() => _manager.Restart(_instance));
        _pair.Click += (_, _) => Shell.Open(_instance.WebAddress + "/pin");
        _web.Click += (_, _) => Shell.Open(_instance.WebAddress);
        _autoStart.Click += (_, _) => _manager.SetAutoStart(_instance, _autoStart.IsChecked == true);
        _more.Click += (_, _) => MoreMenu().IsOpen = true;
    }

    public void Update()
    {
        var instance = _instance;
        var status = instance.Status;

        _dot.Fill = Ui.StatusBrush(status);
        _name.Text = instance.Name;
        _kind.Text = instance.IsService ? "main instance · Apollo service" : instance.FileName;

        var details = new List<string> { Ui.StatusText(instance), $"port {instance.Port}" };
        if (status == InstanceStatus.Running && instance.RunningSince is { } since) details.Add($"since {since:HH:mm}");
        if (status == InstanceStatus.Running && instance.AsAdministrator) details.Add("as administrator: UAC prompts and the lock screen are not streamed");
        if (instance.IsService && !instance.ServiceMissing) details.Add(instance.ServiceAutomatic ? "starts with Windows" : "service does not start with Windows");
        _state.Text = string.Join(" · ", details);

        var problem = instance.IsService && instance.ServiceMissing ? "Apollo's service is not installed. Reinstall Apollo to run the main instance." : instance.Problem;
        _problem.Text = problem ?? "";
        _problem.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;

        var host = instance.Usb?.Address ?? _manager.LanAddress ?? "this PC's address";
        _addressText = Network.WithPort(host, instance.Port);
        _address.Text = _addressText;

        if (instance.Usb is { } usb) {
            var state = usb.State switch {
                UsbState.Connected => "device connected",
                UsbState.NotAnswering => "the device does not answer",
                UsbState.Checking => "finding out the device's network…",
                _ => "not plugged in, or USB tethering is off"
            };
            _usb.Text = $"Only through USB ({usb.AdapterName}) · {state}";
            if (usb.State == UsbState.NotAnswering) _usb.Foreground = Ui.ProblemBrush;
            else _usb.ClearValue(TextBlock.ForegroundProperty);
            _usb.Visibility = Visibility.Visible;
        }
        else {
            _usb.Visibility = Visibility.Collapsed;
        }

        _autoStart.IsChecked = instance.AutoStart;

        _startStop.Content = instance.IsUp ? "Stop" : "Start";
        if (instance.IsUp) _startStop.ClearValue(StyleProperty);
        else Ui.Accent(_startStop);
        _startStop.IsEnabled = !instance.Busy && !(instance.IsService && instance.ServiceMissing);
        _restart.IsEnabled = !instance.Busy && status == InstanceStatus.Running;
        _pair.IsEnabled = _web.IsEnabled = status == InstanceStatus.Running;
    }

    private ContextMenu MoreMenu()
    {
        var log = new MenuItem { Header = "Open log" };
        log.Click += (_, _) => Shell.Edit(_manager.LogPath(_instance));

        var config = new MenuItem { Header = "Edit configuration file", ToolTip = "Changes take effect when the instance restarts" };
        config.Click += (_, _) => Shell.Edit(_instance.ConfigPath);

        var folder = new MenuItem { Header = "Show in folder" };
        folder.Click += (_, _) => Shell.ShowInFolder(_instance.ConfigPath);

        var usb = new MenuItem { Header = "Connect through USB…", ToolTip = "Reach this instance only through a device's USB tethering" };
        usb.Click += (_, _) => UsbWindow.Open(_owner, _manager, _instance);

        var menu = new ContextMenu { PlacementTarget = _more, Placement = PlacementMode.Bottom, Items = { usb, new Separator(), log, config, folder } };

        if (!_instance.IsService) {
            var remove = new MenuItem { Header = "Remove instance…" };
            remove.Click += async (_, _) => {
                if (!ConfirmDialog.Ask(_owner, $"Remove {_instance.Name}?",
                        $"The instance is stopped and its files are deleted: {_instance.FileName}, its app list, its log, and its pairings. " +
                        "Devices paired with it would have to be paired again, were it added back.",
                        "Remove")) return;

                await Guard(() => _manager.Remove(_instance));
            };

            menu.Items.Add(new Separator());
            menu.Items.Add(remove);
        }

        return menu;
    }

    private static async Task Guard(Func<Task> action)
    {
        try {
            await action();
        }
        catch (Exception e) {
            Log.Write("An instance action failed", e);
            MessageBox.Show(e.Message, "Houston", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
