using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Bazaar.Client.Council;
using Bazaar.Client.Kodo;
using Bazaar.Client.Modules;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Presence;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Windows.Tests;

/// <summary>The Windows head ships the Kodo, Council and Presence panes: each loads, resolves to a view and has its palette command.</summary>
public class FeaturePanesCompositionTests
{
    private static readonly string[] _kinds = [PaneKinds.KodoStatus, PaneKinds.KodoFleet, PaneKinds.Council, PaneKinds.Presence];

    [Fact]
    public void The_head_loads_the_three_feature_modules_and_lists_their_kinds()
    {
        var modules = WindowsModules.Create();
        var loaded = ClientModuleHost.Load(modules.OfType<IClientModule>(), ClientHostFacts.Current());
        var registry = PaneRegistry.Compose(loaded.Only(modules));

        foreach (var kind in _kinds)
        {
            Assert.Contains(kind, loaded.Loaded.Select(manifest => manifest.Id));
            Assert.Contains(kind, registry.Kinds);
        }
    }

    [Fact]
    public void The_head_puts_the_kodo_council_and_presence_commands_in_the_palette()
    {
        var modules = WindowsModules.Create();
        var loaded = ClientModuleHost.Load(modules.OfType<IClientModule>(), ClientHostFacts.Current());

        Assert.Contains(loaded.Commands, c => c.Id == KodoMnemonics.StatusCommandId && c.Mnemonic == "kstat");
        Assert.Contains(loaded.Commands, c => c.Id == KodoMnemonics.FleetCommandId && c.Mnemonic == "kfleet");
        Assert.Contains(loaded.Commands, c => c.Id == CouncilPaneModule.OpenCommandId && c.Mnemonic == "council");
        Assert.Contains(loaded.Commands, c => c.Id == PresencePaneModule.OpenCommandId && c.Mnemonic == "presence");
    }

    [AvaloniaFact]
    public void Each_feature_pane_resolves_to_a_view_with_no_source_supplied()
    {
        var modules = WindowsModules.Create();
        var loaded = ClientModuleHost.Load(modules.OfType<IClientModule>(), ClientHostFacts.Current());
        var registry = PaneRegistry.Compose(loaded.Only(modules));

        foreach (var kind in _kinds)
        {
            var pane = registry.Create(new PaneDescriptor(kind, kind, string.Empty, JsonSerializer.SerializeToElement(new { })));
            Assert.IsNotType<GenericPaneViewModel>(pane);
            Assert.True(registry.TryBuildView(pane, out var view), kind);
            Assert.IsAssignableFrom<Avalonia.Controls.Control>(view);
        }
    }
}
