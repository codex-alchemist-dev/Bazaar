using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Theme;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Dashboard.Tests;

/// <summary>
/// The start screen with every section the server now answers (docs/design/28, Start screen; doc 02 work-loop section [PROPOSED]). The model is the real
/// <c>GET /dashboard/since-last-seen</c> body from the end-to-end test when <c>BAZAAR_DASHBOARD_JSON</c> names a file, otherwise a sample of the
/// same shape. With <c>BAZAAR_SCREENSHOT_DIR</c> set the rendered frame is saved as a PNG.
/// </summary>
public class DashboardScreenshotTests
{
    private const string _sample = """
        {"sections":[
          {"title":"Awaiting you","items":[{"label":"Approvals pending","value":"1"},{"label":"Account requests","value":"0"},{"label":"Cards in Review","value":"1"},{"label":"Agents in the Psych Ward","value":"1"}]},
          {"title":"Unread and mentions","items":[{"label":"Unread GCs","value":"4"},{"label":"Unread messages","value":"37"},{"label":"Unread mentions","value":"2"}]},
          {"title":"Agents and Kanban","items":[{"label":"Agents on shift","value":"1"},{"label":"Agents resting","value":"1"},{"label":"Ready","value":"1"},{"label":"In progress","value":"1"},{"label":"Review","value":"2"},{"label":"Done since last seen","value":"1"},{"label":"Loop-guard trips since last seen","value":"1"}]},
          {"title":"Build health","items":[{"label":"Projects tracked","value":"0"},{"label":"Projects with alerts","value":"0"},{"label":"Builds in window","value":"0"},{"label":"Build pass rate","value":"no builds recorded"}]},
          {"title":"Usage today","items":[{"label":"Calls today","value":"3"},{"label":"Tokens today","value":"3600"},{"label":"Estimated cost today","value":"unknown"},{"label":"Lanes near limit","value":"0"}]},
          {"title":"Work loop","items":[{"label":"On shift","value":"2"},{"label":"Wrapping up","value":"1"},{"label":"On break","value":"0"},{"label":"Off shift","value":"3"},{"label":"On vacation","value":"1"},{"label":"Called in","value":"1"},{"label":"Stalled cards being revived","value":"1"},{"label":"Resume wakes since last seen","value":"2"},{"label":"Handed back to Ready since last seen","value":"1"},{"label":"Planning rounds since last seen","value":"1"},{"label":"Last planning round","value":"2026-12-12 19:20 UTC"},{"label":"Handover notes since last seen","value":"3"},{"label":"Last handover note","value":"never"}]}
        ]}
        """;

    [AvaloniaFact]
    public void The_start_screen_lays_out_every_server_section_and_can_be_saved_as_a_screenshot()
    {
        var path = Environment.GetEnvironmentVariable("BAZAAR_DASHBOARD_JSON");
        var json = !string.IsNullOrEmpty(path) && File.Exists(path) ? File.ReadAllText(path) : _sample;
        var model = JsonElement.Parse(json);
        var pane = new DashboardPaneViewModel(new PaneDescriptor(PaneKinds.Dashboard, "Start", string.Empty, model));
        // The client's own theme, as a head applies it: generated resources under the "Bazaar." keys, so tokens, badges and spacing resolve.
        var theme = BundledThemes.Load("graphite");
        var dictionary = ThemeResources(theme);
        Application.Current!.Resources.MergedDictionaries.Add(dictionary);
        Application.Current.RequestedThemeVariant = theme.Base == ThemeBase.Dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
        var view = DashboardPaneView.Create(pane);
        view.Margin = new Avalonia.Thickness(16);
        var window = new Window { Content = view, Width = 1000, Height = 1200 };
        window.Bind(Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty, window.GetResourceObservable("Bazaar.brush.color.background.base"));
        window.Show();

        var titles = view.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToArray();
        foreach (var section in pane.Sections)
        {
            Assert.Contains(section.Title, titles);
        }

        Assert.Contains("Awaiting you", titles);
        Assert.Contains("Agents and Kanban", titles);
        Assert.Contains("Build health", titles);
        Assert.Contains("Usage today", titles);
        Assert.Contains("Work loop", titles);
        // A time figure is text, not a badge (doc 02: the two "Last" items are a UTC time or "never").
        var last = pane.Sections.Single(s => s.Title == "Work loop").Items.Single(i => i.Label == "Last planning round");
        Assert.Null(last.Count);
        Assert.Contains(titles, t => t.Contains(last.Value, StringComparison.Ordinal));
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("BAZAAR_SCREENSHOT_DIR") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            using var file = File.Create(Path.Combine(dir, "dashboard-start-screen.png"));
            frame.Save(file, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
    }

    // Same keys the Linux head writes: "Bazaar.<token>", plus "Bazaar.brush.<token>" for colours.
    private static ResourceDictionary ThemeResources(ThemeDefinition theme)
    {
        var dictionary = new ResourceDictionary();
        foreach (var spec in ThemeTokens.Required)
        {
            var value = theme.Tokens[spec.Name];
            var key = "Bazaar." + spec.Name;
            switch (spec.Kind)
            {
                case TokenKind.Colour:
                    var colour = Color.Parse(value.Length == 9 ? string.Concat("#", value.AsSpan(7, 2), value.AsSpan(1, 6)) : value);
                    dictionary[key] = colour;
                    dictionary["Bazaar.brush." + spec.Name] = new SolidColorBrush(colour);
                    break;
                case TokenKind.Length:
                case TokenKind.Number:
                case TokenKind.Duration:
                    dictionary[key] = double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
                    break;
            }
        }

        return dictionary;
    }
}
