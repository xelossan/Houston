using System.Windows;
using System.Windows.Controls;
using Houston.Core;
using Houston.Services;

namespace Houston;

/// <summary>Chooses whether an instance is reached through any network, or only through one device's USB tethering.</summary>
internal sealed class UsbWindow : Window {
    private readonly InstanceManager _manager;
    private readonly Instance _instance;
    private readonly StackPanel _choices = new();
    private readonly TextBlock _status;
    private readonly Button _save;
    private readonly Button _refresh;
    private string? _chosen;

    private UsbWindow(InstanceManager manager, Instance instance)
    {
        _manager = manager;
        _instance = instance;
        _chosen = manager.UsbOf(instance)?.Id;

        Title = $"Connection of {instance.Name}";
        SizeToContent = SizeToContent.Height;
        Width = 540;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var content = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        content.Children.Add(Ui.Heading("Connect through USB"));
        content.Children.Add(new TextBlock {
            Text = "Through a device's USB tethering, this instance answers only at the PC's address on that cable, " +
                   "so Artemis cannot pick the Wi-Fi address it finds on its own. The PC keeps that address fixed, " +
                   "so it stays the same whenever tethering is turned on, and the PC's internet does not go through the device.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Margin = new Thickness(0, 0, 0, 16)
        });
        content.Children.Add(_choices);

        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Ui.ProblemBrush, Margin = new Thickness(0, 14, 0, 0), Visibility = Visibility.Collapsed };
        content.Children.Add(_status);

        _refresh = new Button { Content = "Refresh", MinWidth = 96 };
        _refresh.Click += (_, _) => Fill();
        _save = Ui.Accent(new Button { Content = "Save", IsDefault = true, MinWidth = 96, Margin = new Thickness(0, 0, 8, 0) });
        _save.Click += async (_, _) => await Save();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 96 };

        var buttons = new Grid { Margin = new Thickness(0, 24, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(_save);
        right.Children.Add(cancel);
        Grid.SetColumn(right, 1);
        buttons.Children.Add(_refresh);
        buttons.Children.Add(right);
        content.Children.Add(buttons);

        Content = content;
        Fill();
    }

    public static void Open(Window owner, InstanceManager manager, Instance instance) => new UsbWindow(manager, instance) { Owner = owner }.ShowDialog();

    private void Fill()
    {
        _choices.Children.Clear();
        Choice(null, "Any network", "Wi-Fi, cable, or USB: whichever address Artemis uses.", true);

        var present = _manager.UsbAdapters();
        var pinned = _manager.PinnedUsbAdapters.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var adapter in present) {
            pinned.TryGetValue(adapter.Id, out var fixedAt);
            var details = new List<string>();
            if (fixedAt != null) details.Add($"this PC at {fixedAt.Address} (fixed)");
            else if (adapter.Address != null) details.Add($"this PC at {adapter.Address}");
            else details.Add("no address yet: turn on USB tethering on the device");
            if ((adapter.Device?.ToString() ?? fixedAt?.Device) is { Length: > 0 } device) details.Add($"device at {device}");
            if (!adapter.Up) details.Add("not connected");
            details.AddRange(Others(adapter.Id));

            Choice(adapter.Id, adapter.Name, $"{adapter.Description}\n{string.Join(" · ", details)}", fixedAt != null || adapter.Address != null);
            pinned.Remove(adapter.Id);
        }

        // set for an instance, but not plugged in now
        foreach (var adapter in pinned.Values) {
            var details = new List<string> { "not plugged in", $"this PC at {adapter.Address} (fixed)" };
            details.AddRange(Others(adapter.Id));
            Choice(adapter.Id, adapter.Name, string.Join(" · ", details), true);
        }

        if (present.Count == 0 && _manager.PinnedUsbAdapters.Count == 0) {
            _choices.Children.Add(Ui.Note("No USB tethering found. Connect the device with a cable and turn on USB tethering on it " +
                                          "(Android: Settings, Network, Hotspot and tethering), then Refresh."));
        }
    }

    private IEnumerable<string> Others(string adapterId) =>
        _manager.UsingUsb(adapterId).Where(i => i != _instance).Select(i => $"also used by {i.Name}");

    private void Choice(string? id, string title, string details, bool enabled)
    {
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
        text.Children.Add(new TextBlock { Text = details, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });

        var radio = new RadioButton {
            GroupName = "usb",
            Content = text,
            IsEnabled = enabled,
            IsChecked = string.Equals(id, _chosen, StringComparison.OrdinalIgnoreCase),
            Margin = new Thickness(0, 0, 0, 12)
        };
        radio.Checked += (_, _) => _chosen = id;
        _choices.Children.Add(radio);
    }

    private async Task Save()
    {
        var current = _manager.UsbOf(_instance)?.Id;
        if (string.Equals(current, _chosen, StringComparison.OrdinalIgnoreCase)) {
            DialogResult = true;
            return;
        }

        UsbAdapter? adapter = null;
        if (_chosen != null) {
            adapter = _manager.UsbAdapters().FirstOrDefault(a => string.Equals(a.Id, _chosen, StringComparison.OrdinalIgnoreCase));
            if (adapter == null && !_manager.PinnedUsbAdapters.Any(a => string.Equals(a.Id, _chosen, StringComparison.OrdinalIgnoreCase))) {
                Show("The device is no longer plugged in. Plug it in, turn on USB tethering, and Refresh.");
                return;
            }

            // set for another instance and not plugged in now: it is enough to refer to it
            adapter ??= new UsbAdapter(_chosen, "", "", false, null, false, null, 24, null);
        }

        _save.IsEnabled = _refresh.IsEnabled = false;
        Show(_chosen == null ? "Opening the instance to every network…" : "Setting the address and the firewall… (up to 20 seconds)", problem: false);
        try {
            await _manager.SetUsb(_instance, adapter);
            DialogResult = true;
        }
        catch (Exception e) {
            Log.Write($"{_instance.Name}: setting the connection failed", e);
            Show(e.Message);
        }
        finally {
            _save.IsEnabled = _refresh.IsEnabled = true;
        }
    }

    private void Show(string message, bool problem = true)
    {
        _status.Text = message;
        if (problem) _status.Foreground = Ui.ProblemBrush;
        else _status.ClearValue(TextBlock.ForegroundProperty);
        _status.Visibility = Visibility.Visible;
    }
}
