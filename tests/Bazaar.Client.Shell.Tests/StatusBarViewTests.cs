using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Bazaar.Client.Theme;
using Bazaar.Client.Theme.Avalonia;

namespace Bazaar.Client.Shell.Tests;

/// <summary>The status bar view draws the <see cref="StatusBarModel"/> and keeps up with it (doc 100 section 2).</summary>
public class StatusBarViewTests
{
    private static (Window Window, StatusBarView View, StatusBarModel Model) Build()
    {
        ThemeApplier.Apply(Application.Current!, BundledThemes.Load("void"));
        var model = new StatusBarModel();
        var view = new StatusBarView(model);
        var window = new Window { Width = 1200, Height = 200, Content = new Border { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom, Child = view } };
        window.Show();
        return (window, view, model);
    }

    private static TextBlock Named(Control root, string name) =>
        root.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == name);

    private static object? Resource(string key) => Application.Current!.FindResource(key);

    [AvaloniaFact]
    public void It_starts_from_the_model_in_sentence_case_with_empty_parts_hidden()
    {
        var (window, view, _) = Build();

        Assert.Equal("Normal", Named(view, StatusBarView.ModeName).Text);
        Assert.False(Named(view, StatusBarView.PendingName).IsVisible);
        Assert.False(Named(view, StatusBarView.OverlayName).IsVisible);
        Assert.False(Named(view, StatusBarView.RegionName).IsVisible);
        Assert.Equal("Connecting", Named(view, StatusBarView.ConnectionName).Text);
        Assert.Equal(StatusBarModel.DefaultHints.Count, view.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Name == StatusBarView.HintsName).Children.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void Mode_pending_overlay_region_and_connection_update_live()
    {
        var (window, view, model) = Build();

        model.Mode = "Insert";
        model.Pending = "3g";
        model.Overlay = "Move to: RyuseiFuda Workday";
        model.Region = "Chat";
        model.Connection = ConnectionState.Live;

        Assert.Equal("Insert", Named(view, StatusBarView.ModeName).Text);
        Assert.Equal("3g", Named(view, StatusBarView.PendingName).Text);
        Assert.True(Named(view, StatusBarView.PendingName).IsVisible);
        Assert.Equal("Move to: RyuseiFuda Workday", Named(view, StatusBarView.OverlayName).Text);
        Assert.Equal("Chat", Named(view, StatusBarView.RegionName).Text);
        Assert.Equal("Live", Named(view, StatusBarView.ConnectionName).Text);

        model.Connection = ConnectionState.Offline;
        model.CacheAge = TimeSpan.FromMinutes(5);
        Assert.Equal("Offline, cache 5 min old", Named(view, StatusBarView.ConnectionName).Text);

        model.ClearTransient();
        Assert.False(Named(view, StatusBarView.PendingName).IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Typing_modes_take_the_accent_selection_fill_and_the_others_stay_neutral()
    {
        var (window, view, model) = Build();
        Border Chip() => (Border)Named(view, StatusBarView.ModeName).Parent!;

        Assert.Equal(Resource("Bazaar.brush.color.surface.raised"), Chip().Background);
        model.Mode = "Command";
        Assert.Equal(Resource("Bazaar.brush.color.accent.subtle"), Chip().Background);
        model.Mode = "Insert";
        Assert.Equal(Resource("Bazaar.brush.color.accent.subtle"), Chip().Background);
        model.Mode = "Palette";
        Assert.Equal(Resource("Bazaar.brush.color.surface.raised"), Chip().Background);
        window.Close();
    }

    [AvaloniaFact]
    public void The_connection_dot_takes_the_health_colour_of_the_state()
    {
        var (window, view, model) = Build();
        IBrush? Dot() => view.GetLogicalDescendants().OfType<Ellipse>().Single().Fill;

        model.Connection = ConnectionState.Live;
        Assert.Equal(Resource("Bazaar.brush.color.health.healthy.background"), Dot());
        model.Connection = ConnectionState.Offline;
        Assert.Equal(Resource("Bazaar.brush.color.health.degraded.background"), Dot());
        model.Connection = ConnectionState.UpdateRequired;
        Assert.Equal(Resource("Bazaar.brush.color.health.failing.background"), Dot());
        Assert.Equal("Update required", Named(view, StatusBarView.ConnectionName).Text);
        window.Close();
    }

    [AvaloniaFact]
    public void Hints_are_key_chips_in_mono_with_plain_labels_and_follow_the_model()
    {
        var (window, view, model) = Build();
        StackPanel Hints() => view.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Name == StatusBarView.HintsName);

        model.Hints = [new("Esc", "cancel"), new("Enter", "run")];

        Assert.Equal(2, Hints().Children.Count);
        var texts = Hints().GetLogicalDescendants().OfType<TextBlock>().ToList();
        Assert.Equal(["Esc", "cancel", "Enter", "run"], texts.Select(t => t.Text));
        Assert.Equal(Resource("Bazaar.font.family.mono"), texts[0].FontFamily);
        Assert.NotEqual(Resource("Bazaar.font.family.mono"), texts[1].FontFamily);
        window.Close();
    }

    [AvaloniaFact]
    public void It_is_the_status_bar_height_on_the_sunken_surface_with_a_subtle_top_hairline()
    {
        var (window, view, _) = Build();
        window.UpdateLayout();

        Assert.Equal((double)Resource("Bazaar.layout.statusbar.height")!, view.Bounds.Height);
        Assert.Equal(Resource("Bazaar.brush.color.surface.sunken"), view.Background);
        Assert.Equal(Resource("Bazaar.brush.color.border.subtle"), view.BorderBrush);
        Assert.Equal(new Thickness(0, 1, 0, 0), view.BorderThickness);
        window.Close();
    }
}
