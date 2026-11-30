using Bazaar.Client.Commands;
using Bazaar.Client.GeneticMemory.Avalonia;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Portability.Avalonia;
using Bazaar.Client.TimeMachine;
using Bazaar.Client.Windows;

namespace Bazaar.Client.Windows.Tests;

public sealed class TimeMachineGeneticMemoryPortabilityCompositionTests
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
    public void The_windows_head_composes_the_three_panes_and_binds_their_palette_commands()
    {
        var router = new CommandRouter();
        var navigator = new RecordingNavigator();
        var registry = PaneRegistry.Compose(
            WindowsModules.Create(),
            new PaneModuleContext().With<ICommandRouter>(router).With<IPaneNavigator>(navigator));

        Assert.Contains(ReplayScrubberViewModel.PaneKind, registry.Kinds);
        Assert.Contains(GeneticMemoryReviewPaneViewModel.PaneKind, registry.Kinds);
        Assert.Contains(PortabilityImportPaneViewModel.PaneKind, registry.Kinds);

        Assert.True(router.TryInvoke(TimeMachineModule.OpenCommandId));
        Assert.True(router.TryInvoke(GeneticMemoryReviewPaneModule.ReviewCommandId));
        Assert.True(router.TryInvoke(PortabilityImportPaneModule.ImportCommandId));
        Assert.Equal(
            [ReplayScrubberViewModel.PaneKind, GeneticMemoryReviewPaneViewModel.PaneKind, PortabilityImportPaneViewModel.PaneKind],
            navigator.Shown);
    }
}
