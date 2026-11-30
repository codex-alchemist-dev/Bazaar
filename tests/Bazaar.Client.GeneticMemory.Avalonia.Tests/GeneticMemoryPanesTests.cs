using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Bazaar.Client.Commands;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.GeneticMemory.Avalonia.Tests;

public class GeneticMemoryPanesTests
{
    private static PaneDescriptor Descriptor() => new(GeneticMemoryReviewPaneViewModel.PaneKind, "Genetic memory", string.Empty, JsonElement.Parse("{}"));

    private sealed class EmptyQueueClient : IGmtQueueClient
    {
        public Task<IReadOnlyList<GmtQueueItem>> ListAsync(GmtReviewerRole role, CancellationToken ct) => Task.FromResult<IReadOnlyList<GmtQueueItem>>([]);

        public Task<GmtDecisionResult> AcceptAsync(Guid id, GmtReviewerRole role, string? editedTitle, string? editedBody, CancellationToken ct) =>
            Task.FromResult(new GmtDecisionResult(true));

        public Task<GmtDecisionResult> RejectAsync(Guid id, GmtReviewerRole role, CancellationToken ct) => Task.FromResult(new GmtDecisionResult(true));
    }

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
    public void The_pane_module_is_a_valid_client_module_that_declares_its_kind_and_palette_command()
    {
        var module = Assert.IsAssignableFrom<IClientModule>(new GeneticMemoryReviewPaneModule());

        Assert.True(ModuleManifestValidator.Validate(module.Manifest).IsValid);
        Assert.Equal([GeneticMemoryReviewPaneViewModel.PaneKind], module.Manifest.PaneKinds);
        Assert.Equal([GeneticMemoryReviewPaneModule.ReviewCommandId], module.Manifest.Commands);
    }

    [Fact]
    public void Without_a_queue_client_the_pane_is_explicitly_unavailable_and_reports_nothing()
    {
        var reports = new List<string>();
        var registry = PaneRegistry.Compose([new GeneticMemoryReviewPaneModule()], new PaneModuleContext(Report: reports.Add));

        var pane = Assert.IsType<GeneticMemoryReviewPaneViewModel>(registry.Create(Descriptor()));

        Assert.Null(pane.Queue);
        Assert.Equal(GeneticMemoryReviewPaneViewModel.UnavailableText, pane.UnavailableMessage);
        Assert.Empty(reports);
    }

    [Fact]
    public void With_a_queue_client_the_pane_wraps_the_existing_review_queue()
    {
        var registry = PaneRegistry.Compose(
            [new GeneticMemoryReviewPaneModule()],
            new PaneModuleContext().With<IGmtQueueClient>(new EmptyQueueClient()));

        var pane = Assert.IsType<GeneticMemoryReviewPaneViewModel>(registry.Create(Descriptor()));

        Assert.NotNull(pane.Queue);
        Assert.Null(pane.UnavailableMessage);
    }

    [Fact]
    public void The_palette_command_brings_the_review_pane_into_view()
    {
        var router = new CommandRouter();
        var navigator = new RecordingNavigator();
        PaneRegistry.Compose(
            [new GeneticMemoryReviewPaneModule()],
            new PaneModuleContext().With<ICommandRouter>(router).With<IPaneNavigator>(navigator));

        Assert.True(router.TryInvoke(GeneticMemoryReviewPaneModule.ReviewCommandId));
        Assert.Equal([GeneticMemoryReviewPaneViewModel.PaneKind], navigator.Shown);
    }

    [AvaloniaFact]
    public void The_unavailable_pane_shows_its_explanation_as_text()
    {
        var registry = PaneRegistry.Compose([new GeneticMemoryReviewPaneModule()]);
        var pane = registry.Create(Descriptor());

        Assert.True(registry.TryBuildView(pane, out var built));
        var view = Assert.IsType<TextBlock>(built);

        Assert.Equal(GeneticMemoryReviewPaneViewModel.UnavailableText, view.Text);
    }

    [AvaloniaFact]
    public void The_connected_pane_renders_the_review_queue_view()
    {
        var registry = PaneRegistry.Compose(
            [new GeneticMemoryReviewPaneModule()],
            new PaneModuleContext().With<IGmtQueueClient>(new EmptyQueueClient()));
        var pane = registry.Create(Descriptor());

        Assert.True(registry.TryBuildView(pane, out var built));

        Assert.IsType<ReviewQueueView>(built);
    }
}
