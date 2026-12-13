using Avalonia.Controls;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.GeneticMemory.Avalonia;

/// <summary>
/// The Genetic Memory Transfer review pane. It wraps the existing <see cref="ReviewQueueViewModel"/> when the head supplies an
/// <see cref="IGmtQueueClient"/>. Without one it shows an explicit unavailable state, and nothing is sent to a server.
/// </summary>
public sealed class GeneticMemoryReviewPaneViewModel : IPaneViewModel
{
    /// <summary>The pane kind this view model is registered under.</summary>
    public const string PaneKind = "bazaar.gmt-review";

    /// <summary>Shown when no review queue client is connected.</summary>
    public const string UnavailableText = "Genetic memory review is not available yet: no review queue is connected to this client.";

    public GeneticMemoryReviewPaneViewModel(ReviewQueueViewModel? queue)
    {
        Queue = queue;
    }

    public string Kind => PaneKind;

    public string Title => "Genetic memory · Review";

    /// <summary>The review queue, or null when no client is connected.</summary>
    public ReviewQueueViewModel? Queue { get; }

    /// <summary>The text of the unavailable state, or null when the queue is connected.</summary>
    public string? UnavailableMessage => Queue is null ? UnavailableText : null;
}

/// <summary>Registers the Genetic Memory review pane and its palette command.</summary>
public sealed class GeneticMemoryReviewPaneModule : IPaneModule, IClientModule
{
    /// <summary>Palette command that opens the review pane.</summary>
    public const string ReviewCommandId = "nav.gmt.review";

    /// <summary>
    /// The reviewer role the pane asks for. The owner reviews from the Bazaar clients (doc 25); the server still decides what the
    /// caller may review from who they are.
    /// </summary>
    private const GmtReviewerRole _reviewer = GmtReviewerRole.Owner;

    /// <summary>The commands this module contributes, with their default mnemonics.</summary>
    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(ReviewCommandId, "Genetic memory review", "memtransfer") { Keywords = ["gmt"] },
    ];

    /// <summary>The manifest the host checks at load (doc 41 section 8).</summary>
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(typeof(GeneticMemoryReviewPaneModule), GeneticMemoryReviewPaneViewModel.PaneKind, [GeneticMemoryReviewPaneViewModel.PaneKind], ["ui:pane"], Commands.Select(c => c.Id).ToArray());

    public string Id => GeneticMemoryReviewPaneViewModel.PaneKind;

    /// <summary>Records the pane kind and the palette command, as the manifest declares them.</summary>
    public void Register(ClientModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var kind in builder.Manifest.PaneKinds)
        {
            builder.AddPaneKind(kind);
        }

        foreach (var command in Commands)
        {
            builder.AddCommand(command);
        }
    }

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);

        PaneCommandBindings.Open(context, ReviewCommandId, GeneticMemoryReviewPaneViewModel.PaneKind);
        registry.Register(GeneticMemoryReviewPaneViewModel.PaneKind, _ => new GeneticMemoryReviewPaneViewModel(CreateQueue(context)));
        registry.RegisterView<GeneticMemoryReviewPaneViewModel>(GeneticMemoryReviewPaneViews.Build);
    }

    private static ReviewQueueViewModel? CreateQueue(PaneModuleContext context) =>
        context.Get<IGmtQueueClient>() is { } client ? new ReviewQueueViewModel(client, _reviewer) : null;
}

/// <summary>The Genetic Memory panes a head ships.</summary>
public static class GeneticMemoryPanes
{
    public static IReadOnlyList<IPaneModule> Modules { get; } = [new GeneticMemoryReviewPaneModule()];
}

/// <summary>The body of the review pane: the review queue when connected, otherwise the unavailable text.</summary>
internal static class GeneticMemoryReviewPaneViews
{
    internal static Control Build(GeneticMemoryReviewPaneViewModel pane)
    {
        if (pane.Queue is not { } queue)
        {
            return new TextBlock { Text = pane.UnavailableMessage, TextWrapping = global::Avalonia.Media.TextWrapping.Wrap, Opacity = 0.7 };
        }

        if (queue.RefreshCommand.CanExecute(null))
        {
            queue.RefreshCommand.Execute(null);
        }

        return new ReviewQueueView { DataContext = queue };
    }
}
