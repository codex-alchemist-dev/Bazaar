using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.TalentPool.Avalonia;

/// <summary>
/// Registers the Talent Pool pane (<see cref="PaneKinds.TalentPool"/>) and the <c>nav.talent</c> palette command. The head hands an
/// <see cref="IPendingToolGrantSource"/> and a <see cref="ToolGrantGate"/> through <see cref="PaneModuleContext.With{T}"/>; without
/// both the pane shows its not-connected state.
/// </summary>
public sealed class TalentPoolPaneModule : IPaneModule, IClientModule
{
    /// <summary>Command id that opens the Talent Pool pane.</summary>
    public const string OpenCommandId = "nav.talent";

    /// <summary>The palette commands this module contributes.</summary>
    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(OpenCommandId, "Talent pool", "talent"),
    ];

    /// <inheritdoc />
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(TalentPoolPaneModule),
        PaneKinds.TalentPool,
        [PaneKinds.TalentPool],
        ["ui:pane"],
        Commands.Select(c => c.Id).ToArray());

    /// <inheritdoc />
    public string Id => PaneKinds.TalentPool;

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

        PaneCommandBindings.Open(context, OpenCommandId, PaneKinds.TalentPool);
        var source = context.Get<IPendingToolGrantSource>();
        var gate = context.Get<ToolGrantGate>();
        registry.Register(PaneKinds.TalentPool, descriptor => new TalentPoolPaneViewModel(descriptor, source, gate));
        registry.RegisterView<TalentPoolPaneViewModel>(TalentPoolPaneView.Create);
    }
}
