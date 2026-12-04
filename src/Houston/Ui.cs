using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Houston.Services;

namespace Houston;

/// <summary>Small pieces shared by the windows, so that they look alike.</summary>
internal static class Ui {
    public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public const string CopyGlyph = "";
    public const string MoreGlyph = "";
    public const string OpenGlyph = "";

    private static readonly Brush Green = Frozen(Color.FromRgb(0x3F, 0xB9, 0x50));
    private static readonly Brush Amber = Frozen(Color.FromRgb(0xE3, 0xA0, 0x08));
    private static readonly Brush Grey = Frozen(Color.FromRgb(0x8B, 0x94, 0x9E));

    public static Brush StatusBrush(InstanceStatus status) => status switch {
        InstanceStatus.Running => Green,
        InstanceStatus.Starting or InstanceStatus.Stopping => Amber,
        _ => Grey
    };

    public static Brush ProblemBrush => Amber;

    public static string StatusText(Instance instance) => instance.Status switch {
        InstanceStatus.Running => "Running",
        InstanceStatus.Starting => "Starting…",
        InstanceStatus.Stopping => "Stopping…",
        _ => "Stopped"
    };

    public static TextBlock Heading(string text) => new() { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };

    public static TextBlock Caption(string text) => new() { Text = text, Opacity = 0.75, Margin = new Thickness(0, 0, 0, 4) };

    public static TextBlock Note(string text) => new() { Text = text, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 18) };

    public static Button Accent(Button button)
    {
        if (Application.Current.TryFindResource("AccentButtonStyle") is Style accent) button.Style = accent;
        return button;
    }

    public static Button IconButton(string glyph, string toolTip) => new() {
        Content = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 14 },
        ToolTip = toolTip,
        Padding = new Thickness(8, 6, 8, 6)
    };

    public static Border Card(UIElement child) => new Border {
        CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(16, 14, 16, 14),
        Margin = new Thickness(0, 0, 0, 10),
        Child = child
    }.WithResource(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush")
     .WithResource(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");

    private static Border WithResource(this Border border, DependencyProperty property, string key)
    {
        border.SetResourceReference(property, key);
        return border;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
