using Bazaar.Client.Commands;
using Bazaar.Client.Core.Panes;
using Bazaar.Client.Modules;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Windows;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Windows.Tests;

/// <summary>The Windows head ships the Talent Pool, Souls and PullRequests panes: each is in the registry and its command opens it.</summary>
public sealed class TalentSoulsPullRequestsCompositionTests
{
    private sealed class RecordingNavigator : IPaneNavigator
    {
        public List<string> Shown { get; } = [];

        public bool Show(string paneKind)
        {
            Shown.Add(paneKind);
            return true;
        }
    }

    [Fact]
    public void The_head_registers_the_three_panes()
    {
        var registry = FirstPartyPanes.CreateRegistry(WindowsModules.Create());

        Assert.True(registry.Contains(PaneKinds.TalentPool));
        Assert.True(registry.Contains(PaneKinds.Souls));
        Assert.True(registry.Contains(PaneKinds.PullRequests));
    }

    [Fact]
    public void The_three_commands_are_loaded_and_open_their_panes()
    {
        var modules = WindowsModules.Create();
        var loaded = ClientModuleHost.Load(modules.OfType<IClientModule>(), ClientHostFacts.Current());
        var commandIds = loaded.Commands.Select(command => command.Id).ToArray();
        Assert.Contains("nav.talent", commandIds);
        Assert.Contains("nav.souls", commandIds);
        Assert.Contains("nav.pulls", commandIds);
        Assert.DoesNotContain(loaded.Skipped, skip => skip.ModuleId is PaneKinds.TalentPool or PaneKinds.Souls or PaneKinds.PullRequests);

        var router = new CommandRouter();
        var navigator = new RecordingNavigator();
        var features = new PaneModuleContext()
            .With<ICommandRouter>(router)
            .With<IPaneNavigator>(navigator);
        _ = FirstPartyPanes.CreateRegistry(modules, features: features);

        Assert.True(router.TryInvoke("nav.talent"));
        Assert.True(router.TryInvoke("nav.souls"));
        Assert.True(router.TryInvoke("nav.pulls"));
        Assert.Equal([PaneKinds.TalentPool, PaneKinds.Souls, PaneKinds.PullRequests], navigator.Shown);
    }
}
