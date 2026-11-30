using System.Text.Json;
using Avalonia.Headless.XUnit;
using Bazaar.Client.Core.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Client.Windows;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Windows.Tests;

/// <summary>
/// The Windows head composes the Health, Twin, Archive, Company memory and Hive panes (doc 25, Modules and client panels). Each
/// kind builds its own view model from a valid model, and the desktop head does not list the phone approvals pane.
/// </summary>
public sealed class WindowsPaneCompositionTests
{
    private static readonly (string Kind, string Model)[] _validModels =
    [
        (PaneKinds.Health, """{"projects":[]}"""),
        (PaneKinds.Twin, """{"projects":[]}"""),
        (PaneKinds.Archive, """{"chapters":[]}"""),
        (PaneKinds.CompanyMemory, """{"decisions":[],"links":[]}"""),
        // This head supplies no IHiveGrantActions, so the Hive pane builds with its grant buttons disabled.
        (PaneKinds.Hive, """{"reviewDays":30,"grants":[],"copies":[]}"""),
    ];

    private static PaneRegistry Compose() => FirstPartyPanes.CreateRegistry(WindowsModules.Create());

    private static PaneDescriptor Descriptor(string kind, string model) =>
        new(kind, kind, string.Empty, JsonSerializer.Deserialize<JsonElement>(model));

    [Fact]
    public void Every_new_pane_kind_is_registered()
    {
        var registry = Compose();

        foreach (var (kind, _) in _validModels)
        {
            Assert.True(registry.Contains(kind), kind);
        }
    }

    [Fact]
    public void Every_new_pane_kind_builds_its_own_view_model()
    {
        var registry = Compose();

        foreach (var (kind, model) in _validModels)
        {
            var pane = registry.Create(Descriptor(kind, model));

            Assert.IsNotType<GenericPaneViewModel>(pane);
        }
    }

    [AvaloniaFact]
    public void Every_new_pane_kind_has_a_view()
    {
        var registry = Compose();

        foreach (var (kind, model) in _validModels)
        {
            Assert.NotNull(registry.CreateView(registry.Create(Descriptor(kind, model))));
        }
    }

    [Fact]
    public void Phone_approvals_and_the_second_analytics_pane_are_not_listed()
    {
        var registry = Compose();

        Assert.False(registry.Contains(PaneKinds.Approvals));
        Assert.False(registry.Contains(PaneKinds.Analytics));
        Assert.True(registry.Contains(PaneKinds.AgentAnalytics));
    }
}
