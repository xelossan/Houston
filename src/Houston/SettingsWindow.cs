using System.Windows;
using System.Windows.Controls;
using Houston.Services;

namespace Houston;

/// <summary>Starting with Windows, and where Apollo and Houston keep their files.</summary>
internal sealed class SettingsWindow : Window {
    private readonly CheckBox _autostart;
    private readonly TextBlock _status;
    private readonly bool _autostartBefore;

    private SettingsWindow(InstanceManager manager)
    {
        Title = "Houston settings";
        SizeToContent = SizeToContent.Height;
        Width = 500;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var content = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };

        content.Children.Add(Ui.Heading("Start with Windows"));
        try {
            _autostartBefore = Autostart.StartsAtLogon();
        }
        catch (Exception e) {
            Log.Write("Reading the autostart state failed", e);
        }

        _autostart = new CheckBox { Content = "Start Houston when I sign in", IsChecked = _autostartBefore };
        content.Children.Add(_autostart);
        content.Children.Add(Ui.Note(
            "Houston starts the instances set to \"Start with Houston\". It needs administrator rights to start Apollo as SYSTEM, " +
            "and gets them from its scheduled task \"Houston\", so Windows does not ask each time. " +
            "The main instance is Apollo's own service and starts with Windows either way."));

        content.Children.Add(Ui.Heading("Files"));
        var apollo = manager.Apollo;
        content.Children.Add(Link($"Apollo {apollo.Version ?? ""} configuration: {apollo.ConfigDirectory}", apollo.ConfigDirectory));
        content.Children.Add(Link($"Houston's settings and log: {InstanceManager.DataDirectory}", InstanceManager.DataDirectory));

        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Ui.ProblemBrush, Margin = new Thickness(0, 14, 0, 0), Visibility = Visibility.Collapsed };
        content.Children.Add(_status);

        var save = Ui.Accent(new Button { Content = "Save", IsDefault = true, MinWidth = 96, Margin = new Thickness(0, 0, 8, 0) });
        save.Click += (_, _) => Save();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 96 };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 24, 0, 0) };
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        content.Children.Add(buttons);

        Content = content;
    }

    public static void Open(Window owner, InstanceManager manager) => new SettingsWindow(manager) { Owner = owner }.ShowDialog();

    private static TextBlock Link(string text, string folder)
    {
        var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(text));
        link.Click += (_, _) => Shell.Open(folder);
        return new TextBlock(link) { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    }

    private void Save()
    {
        var atLogon = _autostart.IsChecked == true;
        if (atLogon != _autostartBefore) {
            try {
                Autostart.Register(atLogon);
            }
            catch (Exception e) {
                Log.Write("Changing autostart failed", e);
                _status.Text = $"Could not change starting with Windows: {e.Message}";
                _status.Visibility = Visibility.Visible;
                return;
            }
        }

        DialogResult = true;
    }
}
