using System.Text.Json;
using Avalonia.Headless.XUnit;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Core.Panes;
using Bazaar.Client.GitGui;
using Bazaar.Client.Hive;
using Bazaar.Client.Hive.Grants;
using Bazaar.Client.Modules;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Client.SharedWire;
using Bazaar.Client.Windows;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Windows.Tests;

/// <summary>
/// The Windows head composes the Health, Twin, Archive, Company memory and Hive panes (doc 25, Modules and client panels). Each
/// kind goes through the module host the head uses, builds its own view model from a valid model, and the desktop head does not
/// list the phone approvals pane.
/// </summary>
public sealed class WindowsPaneCompositionTests
{
    private static readonly (string Kind, string Model)[] _validModels =
    [
        (PaneKinds.Health, """{"projects":[]}"""),
        (PaneKinds.Twin, """{"projects":[]}"""),
        (PaneKinds.Archive, """{"chapters":[]}"""),
        (PaneKinds.CompanyMemory, """{"decisions":[],"links":[]}"""),
        // With no grant actions the Hive pane builds with its grant buttons disabled, so the pane still works without the server module.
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
    public void Every_new_pane_module_survives_the_module_host_the_head_uses()
    {
        // The head keeps only the pane modules whose manifests loaded (Windows Program: loaded.Only(modules)). This is the path the head takes.
        var modules = WindowsModules.Create();
        var loaded = ClientModuleHost.Load(modules.OfType<IClientModule>(), ClientHostFacts.Current(), _ => { });
        var shipped = loaded.Only(modules);

        foreach (var (kind, _) in _validModels)
        {
            Assert.Contains(shipped, module => module.Id == kind);
        }
    }

    [Fact]
    public void Git_community_and_terminal_panes_load_through_the_loader_path()
    {
        // These panes were silently dropped on Windows: the head keeps only IClientModule entries (ClientModuleLoadResult.Only).
        string[] kinds =
        [
            GitGuiPaneKinds.View, GitGuiPaneKinds.Prs, GitGuiPaneKinds.Pr, GitGuiPaneKinds.Diff,
            PaneKinds.CommunityDrafts, PaneKinds.CommunityLog, PaneKinds.Terminal,
        ];
        var modules = WindowsModules.Create();
        var loaded = ClientModuleHost.Load(modules.OfType<IClientModule>(), ClientHostFacts.Current(), _ => { });
        var shipped = loaded.Only(modules);

        foreach (var kind in kinds)
        {
            Assert.Contains(shipped, module => module.Id == kind);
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
    public async Task Hive_grant_actions_go_through_the_shared_wire_when_the_head_supplies_them()
    {
        await using var shared = SharedWireClient.Create(
            ServerEndpoint.Development,
            new FileCursorStore(Path.Combine(Path.GetTempPath(), "bazaar-windows-head-" + Guid.NewGuid().ToString("N"), "cursors.json")),
            "panes-test",
            "windows",
            "test");

        var context = new PaneModuleContext().WithHiveGrants(shared.Requester);

        Assert.IsType<WireHiveGrantActions>(context.Get<IHiveGrantActions>());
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
