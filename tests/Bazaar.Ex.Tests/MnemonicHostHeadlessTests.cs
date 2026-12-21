using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Bazaar.Client.Input;
using Bazaar.Ex;
using Bazaar.Ex.Head;

namespace Bazaar.Ex.Tests;

public class MnemonicHostHeadlessTests
{
    private sealed record Harness(Window Window, TextBox Input, MnemonicLiveRegion Region, MnemonicHost Host, List<string> Commands, List<string?> Overlays);

    private static Harness Build()
    {
        var input = new TextBox();
        var region = new MnemonicLiveRegion();
        var window = new Window
        {
            Content = new StackPanel { Orientation = Orientation.Vertical, Children = { input, region.Control } },
        };
        window.Show();

        var resolution = MnemonicResolver.Resolve(NavigationDefaults.Assignments);
        var session = MnemonicSession.TryCreate(resolution, [KeyStroke.OfChar('p')])!;
        var host = new MnemonicHost(window, session, region);
        var commands = new List<string>();
        var overlays = new List<string?>();
        host.CommandInvoked += (_, id) => commands.Add(id);
        host.OverlayChanged += (_, overlay) => overlays.Add(overlay);
        return new Harness(window, input, region, host, commands, overlays);
    }

    private static void Press(Window window, Key key, string? symbol = null) =>
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, symbol);

    [AvaloniaFact]
    public void Typing_a_navigation_mnemonic_and_Enter_runs_it_and_speaks_the_target()
    {
        var harness = Build();

        Press(harness.Window, Key.N, "n");
        Press(harness.Window, Key.G, "g");
        Press(harness.Window, Key.C, "c");
        Press(harness.Window, Key.D1, "1");
        Press(harness.Window, Key.Enter);

        Assert.Equal([NavigationDefaults.GcFirstCommandId], harness.Commands);
        Assert.Equal("GC list, first chat.", harness.Region.Control.Text);
    }

    [AvaloniaFact]
    public void Pending_mnemonic_shows_the_overlay_text_through_the_live_region()
    {
        var harness = Build();

        Press(harness.Window, Key.N, "n");
        Press(harness.Window, Key.G, "g");
        Press(harness.Window, Key.C, "c");
        Press(harness.Window, Key.D1, "1");

        Assert.Equal("Move to: GC list, first chat", harness.Overlays[^1]);
        Assert.Empty(harness.Commands);
    }

    [AvaloniaFact]
    public void I_moves_focus_into_the_first_text_input_and_Escape_releases_it()
    {
        var harness = Build();

        Press(harness.Window, Key.I, "i");
        Assert.True(harness.Input.IsFocused);

        Press(harness.Window, Key.Escape);
        Assert.Null(harness.Window.FocusManager?.GetFocusedElement());
    }

    [AvaloniaFact]
    public void Letters_typed_into_a_focused_text_input_are_not_taken_as_mnemonics()
    {
        var harness = Build();
        harness.Input.Focus();

        Press(harness.Window, Key.N, "n");
        Press(harness.Window, Key.G, "g");
        Press(harness.Window, Key.C, "c");
        Press(harness.Window, Key.D1, "1");
        Press(harness.Window, Key.Enter);

        Assert.Empty(harness.Commands);
    }

    [AvaloniaFact]
    public void Disposing_the_host_stops_it_seeing_keys()
    {
        var harness = Build();
        harness.Host.Dispose();

        Press(harness.Window, Key.N, "n");
        Press(harness.Window, Key.G, "g");
        Press(harness.Window, Key.C, "c");
        Press(harness.Window, Key.D1, "1");
        Press(harness.Window, Key.Enter);

        Assert.Empty(harness.Commands);
    }

    [AvaloniaFact]
    public void Live_region_sets_its_politeness_and_text()
    {
        var region = new MnemonicLiveRegion();

        region.Announce("Unread.", AnnouncePriority.Assertive);

        Assert.Equal("Unread.", region.Control.Text);
        Assert.Equal(Avalonia.Automation.AutomationLiveSetting.Assertive, Avalonia.Automation.AutomationProperties.GetLiveSetting(region.Control));
    }

    [AvaloniaFact]
    public void Shift_Enter_raises_the_suggest_request_and_does_not_run_the_command()
    {
        var harness = Build();
        var requested = new List<string>();
        harness.Host.AiSuggestRequested += (_, typed) => requested.Add(typed);

        Press(harness.Window, Key.N, "n");
        Press(harness.Window, Key.G, "g");
        Press(harness.Window, Key.C, "c");
        harness.Window.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.None, null);

        Assert.Equal(["ngc"], requested);
        Assert.Empty(harness.Commands);
        harness.Host.Dispose();
    }

    [AvaloniaFact]
    public void While_focus_is_inside_a_modal_sheet_the_host_stands_aside()
    {
        var harness = Build();
        var ok = new Button { Content = "OK" };
        var modal = new Border { Child = ok };
        modal.Classes.Add(MnemonicHost.ModalClass);
        ((StackPanel)harness.Window.Content!).Children.Add(modal);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        ok.Focus();

        Press(harness.Window, Key.N, "n");
        Press(harness.Window, Key.G, "g");
        Press(harness.Window, Key.C, "c");
        Press(harness.Window, Key.D1, "1");
        Press(harness.Window, Key.Enter);

        Assert.Empty(harness.Commands);
        Assert.Empty(harness.Overlays);
        harness.Host.Dispose();
    }

    [AvaloniaFact]
    public void While_a_modal_sheet_shows_on_the_overlay_layer_the_host_stands_aside_with_the_focus_left_outside()
    {
        // The window template, and with it the overlay layer, comes from the Fluent theme; it is removed again at the end.
        var app = Avalonia.Application.Current!;
        var fluent = new Avalonia.Themes.Fluent.FluentTheme();
        app.Styles.Add(fluent);
        try
        {
            StandsAside();
        }
        finally
        {
            app.Styles.Remove(fluent);
        }
    }

    private static void StandsAside()
    {
        var harness = Build();
        harness.Window.UpdateLayout();
        var modal = new Border { Child = new Button { Content = "OK" } };
        modal.Classes.Add(MnemonicHost.ModalClass);
        var layer = Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(harness.Window)!;
        layer.Children.Add(modal);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Press(harness.Window, Key.N, "n");
        Press(harness.Window, Key.G, "g");
        Press(harness.Window, Key.C, "c");
        Press(harness.Window, Key.D1, "1");
        Press(harness.Window, Key.Enter);
        Assert.Empty(harness.Commands);

        // Once the sheet closes the keys reach the host again.
        layer.Children.Remove(modal);
        Press(harness.Window, Key.N, "n");
        Press(harness.Window, Key.G, "g");
        Press(harness.Window, Key.C, "c");
        Press(harness.Window, Key.D1, "1");
        Press(harness.Window, Key.Enter);
        Assert.Equal([NavigationDefaults.GcFirstCommandId], harness.Commands);
        harness.Host.Dispose();
    }
}
