using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Houston.Core;
using Houston.Services;

namespace Houston;

/// <summary>Asks for the name and port of a new instance, then creates and starts it.</summary>
internal sealed class AddInstanceWindow : Window {
    private readonly InstanceManager _manager;
    private readonly TextBox _name;
    private readonly TextBox _port;
    private readonly CheckBox _autoStart;
    private readonly CheckBox _streamAudio;
    private readonly TextBlock _portNote;
    private readonly TextBlock _status;

    private AddInstanceWindow(InstanceManager manager)
    {
        _manager = manager;

        Title = "Add an Apollo instance";
        SizeToContent = SizeToContent.Height;
        Width = 480;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        string name;
        int port;
        try {
            (name, port) = manager.Suggest();
        }
        catch (InvalidOperationException e) {
            (name, port) = ("", 0);
            Log.Write("Suggesting a port failed", e);
        }

        var content = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        content.Children.Add(Ui.Heading("New instance"));
        content.Children.Add(new TextBlock {
            Text = "One instance streams one screen to one device. Its settings are copied from the main instance; " +
                   "its web UI uses the same login.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Margin = new Thickness(0, 0, 0, 16)
        });

        content.Children.Add(Ui.Caption("Name, as Artemis and Moonlight show the host"));
        _name = new TextBox { Text = name, Margin = new Thickness(0, 0, 0, 12) };
        content.Children.Add(_name);

        content.Children.Add(Ui.Caption("Port"));
        _port = new TextBox { Text = port > 0 ? port.ToString(CultureInfo.InvariantCulture) : "", Width = 120, HorizontalAlignment = HorizontalAlignment.Left };
        _port.TextChanged += (_, _) => UpdatePortNote();
        content.Children.Add(_port);
        _portNote = Ui.Note("");
        content.Children.Add(_portNote);

        _streamAudio = new CheckBox { Content = "Stream audio", IsChecked = manager.MainStreamsAudio };
        content.Children.Add(_streamAudio);
        content.Children.Add(Ui.Note("Off for a device that is only a screen: the instance then leaves Windows' sound alone. " +
                                     "Several instances streaming audio at once keep switching the default output."));

        _autoStart = new CheckBox { Content = "Start with Houston", IsChecked = true };
        content.Children.Add(_autoStart);

        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Ui.ProblemBrush, Margin = new Thickness(0, 14, 0, 0), Visibility = Visibility.Collapsed };
        content.Children.Add(_status);

        var create = Ui.Accent(new Button { Content = "Add", IsDefault = true, MinWidth = 96, Margin = new Thickness(0, 0, 8, 0) });
        create.Click += (_, _) => Create();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 96 };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 24, 0, 0) };
        buttons.Children.Add(create);
        buttons.Children.Add(cancel);
        content.Children.Add(buttons);

        Content = content;
        UpdatePortNote();
        Loaded += (_, _) => {
            Keyboard.Focus(_name);
            _name.SelectAll();
        };
    }

    public static void Open(Window owner, InstanceManager manager) => new AddInstanceWindow(manager) { Owner = owner }.ShowDialog();

    private void UpdatePortNote()
    {
        var host = _manager.LanAddress ?? "<this PC>";
        _portNote.Text = Ports.Parse(_port.Text) is { } port && Ports.IsValid(port)
            ? $"Uses ports {port - Ports.Below}–{port + Ports.Above}. In Artemis, add the PC as {host}:{port}."
            : "Every instance needs its own port; Apollo also uses the ports from 5 below to 21 above it.";
    }

    private void Create()
    {
        var name = _name.Text.Trim();
        if (name.Length == 0) {
            Show("Enter a name.");
            return;
        }

        if (_manager.Instances.Any(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase))) {
            Show("Another instance already has this name; Artemis would show both the same way.");
            return;
        }

        if (Ports.Parse(_port.Text) is not { } port) {
            Show("Enter a port number.");
            return;
        }

        if (_manager.CheckPort(port) is { } problem) {
            Show(problem);
            return;
        }

        try {
            _manager.Add(name, port, _autoStart.IsChecked == true, _streamAudio.IsChecked == true);
            DialogResult = true;
        }
        catch (Exception e) {
            Log.Write("Adding an instance failed", e);
            Show($"The instance could not be created: {e.Message}");
        }
    }

    private void Show(string message)
    {
        _status.Text = message;
        _status.Visibility = Visibility.Visible;
    }
}
