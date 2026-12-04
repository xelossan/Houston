using System.Windows;
using System.Windows.Controls;
using Houston.Services;

namespace Houston;

internal partial class MainWindow : Window {
    private readonly InstanceManager _manager;
    private readonly List<InstanceCard> _cards = [];
    private string _cardsFor = "";

    public MainWindow(InstanceManager manager)
    {
        _manager = manager;
        InitializeComponent();

        manager.Changed += Refresh;
        Closed += (_, _) => manager.Changed -= Refresh;
        Refresh();
    }

    private void Refresh()
    {
        var instances = _manager.Instances;
        var key = string.Join("|", instances.Select(i => i.Key));

        if (key != _cardsFor) {
            _cardsFor = key;
            _cards.Clear();
            Cards.Children.Clear();

            foreach (var instance in instances) {
                var card = new InstanceCard(this, _manager, instance);
                _cards.Add(card);
                Cards.Children.Add(card);
            }

            if (_manager.Apollo.Exists && instances.All(i => i.IsService)) Cards.Children.Add(AddHint());
        }

        foreach (var card in _cards) card.Update();

        var apollo = _manager.Apollo;
        AddButton.IsEnabled = apollo.Exists;
        StartAllButton.IsEnabled = instances.Any(i => !i.IsUp && !i.Busy);
        StopAllButton.IsEnabled = instances.Any(i => i.IsUp && !i.Busy);

        StatusText.Text = !apollo.Exists
            ? $"Apollo was not found in {apollo.Directory}. Install it from github.com/ClassicOldSong/Apollo and open Houston again."
            : !Elevation.IsElevated
                ? "Houston is not running as administrator, so it cannot start Apollo."
                : $"Apollo {apollo.Version} in {apollo.Directory} · every instance is a separate host in Artemis, with its own virtual display";
    }

    private UIElement AddHint()
    {
        var add = Ui.Accent(new Button { Content = "Add instance", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) });
        add.Click += Add_Click;

        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = "One more screen?", FontSize = 16, FontWeight = FontWeights.SemiBold });
        content.Children.Add(new TextBlock {
            Text = "Every device that should be a screen of its own needs its own Apollo instance: one Apollo streams one virtual display. " +
                   "Add an instance for each extra device, then add the PC in Artemis with that instance's address.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Margin = new Thickness(0, 6, 0, 0)
        });
        content.Children.Add(add);
        return Ui.Card(content);
    }

    private void Add_Click(object sender, RoutedEventArgs e) => AddInstanceWindow.Open(this, _manager);

    private void StartAll_Click(object sender, RoutedEventArgs e) => _manager.StartAll();

    private async void StopAll_Click(object sender, RoutedEventArgs e)
    {
        try {
            await _manager.StopAll();
        }
        catch (Exception ex) {
            Log.Write("Stopping all instances failed", ex);
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => SettingsWindow.Open(this, _manager);
}
