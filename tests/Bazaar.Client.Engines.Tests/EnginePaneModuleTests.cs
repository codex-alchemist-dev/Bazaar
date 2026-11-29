using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Engines;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Engines;

namespace Bazaar.Client.Engines.Tests;

public class EnginePaneModuleTests
{
    [Fact]
    public void Module_registers_no_pane_kind()
    {
        var registry = new PaneRegistry();

        new EnginePaneModule().Register(registry, new PaneModuleContext());

        Assert.Empty(registry.Kinds);
        Assert.Equal("engine", new EnginePaneModule().Id);
    }

    [AvaloniaFact]
    public void Registry_builds_the_engine_view_under_the_pane_title()
    {
        var registry = PaneRegistry.Compose([new EnginePaneModule()]);
        var pane = new EnginePaneViewModel(Descriptor("godot.scene-tree", "{\"name\":\"Main\"}"));

        var view = registry.CreateView(pane);

        Assert.IsType<EnginePaneView>(Unwrap(view));
        Assert.Contains("Main", Texts(view));
    }

    [Fact]
    public void Engine_view_model_is_a_pane_view_model()
    {
        var pane = new EnginePaneViewModel(Descriptor("godot.scene-tree", "{}"));

        var asPane = Assert.IsAssignableFrom<IPaneViewModel>(pane);
        Assert.Equal("godot.scene-tree", asPane.Kind);
        Assert.Equal("Title", asPane.Title);
    }

    /// <summary>The body under the title chrome that <c>CreateView</c> adds: the second child of the title stack.</summary>
    private static Control Unwrap(Control view) => view is StackPanel { Children.Count: 2 } panel ? (Control)panel.Children[1] : view;

    private static List<string> Texts(Control view) =>
        view.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToList();

    private static PaneDescriptor Descriptor(string kind, string json) =>
        new(kind, "Title", EngineCapability.Scenes, JsonElement.Parse(json));
}
