using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Bazaar.Client.Theme.Avalonia.Tests;

/// <summary>
/// Renders the stock controls under each bundled theme after <see cref="ThemeApplier.Apply"/>, so a person can judge the look
/// (PNGs land in <c>BAZAAR_SCREENSHOT_DIR</c> when set) and so a blank or unstyled frame fails.
/// </summary>
public class ControlGalleryTests
{
    private static readonly string[] _models = ["Haiku", "Sonnet", "Opus"];

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public void Control_gallery_renders_in_each_bundled_theme(string name)
    {
        var app = Application.Current!;
        ThemeApplier.Apply(app, BundledThemes.Load(name));
        var focusTarget = new Button { Content = "Focused" };
        var focusedField = new TextBox { Text = "Focused field" };
        // The field holds real focus; the button shows the keyboard focus ring through its pseudo-class, as a Tab would set it. Set
        // before the first frame so the frame shows the settled ring, not the start of its hover transition.
        ((IPseudoClasses)focusTarget.Classes).Set(":focus-visible", true);
        var window = new Window { Width = 880, Height = 620, Content = Gallery(focusTarget, focusedField) };
        window.Show();
        focusedField.Focus();

        Screenshots.Save(window, "gallery-" + name);

        Assert.Equal(BundledThemes.Load(name).Name, ThemeApplier.AppliedThemeName(app));
        window.Close();
    }

    private static Border Gallery(Button focusTarget, TextBox focusedField)
    {
        var buttons = Row(
            new Button { Content = "Default" },
            new Button { Content = "Create company", Classes = { ThemeStyleClasses.Primary } },
            new Button { Content = "Disabled", IsEnabled = false },
            new Button { Content = "Subtle", Classes = { ThemeStyleClasses.Subtle } },
            new Button { Content = "Delete", Classes = { ThemeStyleClasses.Danger } },
            focusTarget);
        var fields = Row(
            new TextBox { PlaceholderText = "Search chats  /", Width = 200 },
            new TextBox { Text = "Codex Alchemist", Width = 200 },
            Sized(focusedField, 200));
        var toggles = Row(
            new CheckBox { Content = "Notify me", IsChecked = true },
            new CheckBox { Content = "Mute", IsChecked = false },
            new ToggleSwitch { IsChecked = true, OnContent = "On", OffContent = "Off" },
            new ToggleSwitch { IsChecked = false, OnContent = "On", OffContent = "Off" },
            new ComboBox { ItemsSource = _models, SelectedIndex = 1, Width = 140 });
        var list = new ListBox
        {
            ItemsSource = new[] { "# general", "# build-health", "Charles (DM)", "# design-review" },
            SelectedIndex = 1,
            Width = 260,
        };
        var tabs = new TabControl
        {
            Width = 300,
            ItemsSource = null,
            Items =
            {
                new TabItem { Header = "Chat", Content = Caption("Messages appear here.") },
                new TabItem { Header = "Board" },
                new TabItem { Header = "Vault" },
            },
            SelectedIndex = 0,
        };
        var scroller = new ScrollViewer
        {
            Height = 96,
            Width = 220,
            Content = new TextBlock { Text = string.Join('\n', Enumerable.Range(1, 30).Select(i => $"Log line {i}")) },
        };
        // A ToolTip opens in its own popup, which the window frame does not capture, so this border wears the mapped tool tip keys.
        var tooltip = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = "Open the palette  Space Space", FontSize = 12 },
        };
        tooltip.Bind(Border.BackgroundProperty, tooltip.GetResourceObservable("ToolTipBackground"));
        tooltip.Bind(Border.BorderBrushProperty, tooltip.GetResourceObservable("ToolTipBorderBrush"));
        tooltip.Child.Bind(TextBlock.ForegroundProperty, tooltip.GetResourceObservable("ToolTipForeground"));
        var lower = Row(Section("List", list), Section("Tabs", tabs), Section("Scroll and tool tip", new StackPanel { Spacing = 12, Children = { scroller, tooltip } }));
        lower.VerticalAlignment = VerticalAlignment.Top;

        var surface = new Border
        {
            Padding = new Thickness(24),
            Margin = new Thickness(16),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 14,
                Children =
                {
                    Section("Buttons", buttons),
                    new Separator(),
                    Section("Fields", fields),
                    new Separator(),
                    Section("Choices", toggles),
                    new Separator(),
                    lower,
                },
            },
        };
        surface.Bind(Border.BackgroundProperty, surface.GetResourceObservable("Bazaar.brush.color.background.surface"));
        surface.Bind(Border.BorderBrushProperty, surface.GetResourceObservable("Bazaar.brush.color.border.subtle"));
        return surface;
    }

    private static TextBox Sized(TextBox box, double width)
    {
        box.Width = width;
        return box;
    }

    private static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.AddRange(children);
        return row;
    }

    private static TextBlock Caption(string text)
    {
        var block = new TextBlock { Text = text, Margin = new Thickness(0, 8) };
        block.Bind(TextBlock.ForegroundProperty, block.GetResourceObservable("Bazaar.brush.color.text.secondary"));
        return block;
    }

    private static StackPanel Section(string label, Control content)
    {
        var header = new TextBlock { Text = label.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeight.SemiBold, LetterSpacing = 0.6 };
        header.Bind(TextBlock.ForegroundProperty, header.GetResourceObservable("Bazaar.brush.color.text.muted"));
        return new StackPanel { Spacing = 8, Children = { header, content } };
    }
}
