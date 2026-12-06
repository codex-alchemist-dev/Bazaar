using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.PullRequests;

/// <summary>
/// Registers the pull-requests pane (<see cref="PaneKinds.PullRequests"/>) and the <c>nav.pulls</c> palette command. The head hands an
/// <see cref="IPullRequestClient"/> through <see cref="PaneModuleContext.With{T}"/>; without one the pane shows its not-connected state.
/// A head may also hand an <see cref="IOwnerActionGate"/> (the owner's signed merge path); without one every merge is refused.
/// </summary>
public sealed class PullRequestsPaneModule : IPaneModule, IClientModule
{
    /// <summary>Command id that opens the pull-requests pane.</summary>
    public const string OpenCommandId = "nav.pulls";

    /// <summary>The palette commands this module contributes.</summary>
    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(OpenCommandId, "Pull requests", "pulls"),
    ];

    /// <inheritdoc />
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(PullRequestsPaneModule),
        PaneKinds.PullRequests,
        [PaneKinds.PullRequests],
        ["ui:pane"],
        Commands.Select(c => c.Id).ToArray());

    /// <inheritdoc />
    public string Id => PaneKinds.PullRequests;

    /// <inheritdoc />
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

    /// <inheritdoc />
    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);

        PaneCommandBindings.Open(context, OpenCommandId, PaneKinds.PullRequests);
        var client = context.Get<IPullRequestClient>();
        var gate = context.Get<IOwnerActionGate>();
        registry.Register(PaneKinds.PullRequests, descriptor => new PullRequestsPaneViewModel(descriptor, client, gate));
        registry.RegisterView<PullRequestsPaneViewModel>(PullRequestsPaneView.Create);
    }
}
