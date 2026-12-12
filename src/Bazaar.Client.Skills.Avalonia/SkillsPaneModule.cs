using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Org;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Skills.Avalonia;

/// <summary>
/// Registers the Skills pane (<see cref="PaneKinds.Skills"/>, doc 99 section 3.8, PROPOSED) and its palette command. The head hands an
/// <see cref="ISkillsPort"/> through <see cref="PaneModuleContext.With{T}"/>; a <see cref="SkillApprovalGate"/> and an <see cref="IOrgSnapshotSource"/>
/// are optional. Without the port the pane shows its not-connected state; without the gate Approve is not offered.
/// </summary>
public sealed class SkillsPaneModule : IPaneModule, IClientModule
{
    /// <summary>Command id that opens the pane.</summary>
    public const string OpenCommandId = "nav.skills";

    /// <summary>The palette commands this module contributes.</summary>
    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(OpenCommandId, "Skills: review, approve and grant", "skills"),
    ];

    /// <inheritdoc />
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(SkillsPaneModule),
        PaneKinds.Skills,
        [PaneKinds.Skills],
        ["ui:pane"],
        Commands.Select(c => c.Id).ToArray());

    /// <inheritdoc />
    public string Id => PaneKinds.Skills;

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

        PaneCommandBindings.Open(context, OpenCommandId, PaneKinds.Skills);
        var port = context.Get<ISkillsPort>();
        var gate = context.Get<SkillApprovalGate>();
        var org = context.Get<IOrgSnapshotSource>();
        registry.Register(PaneKinds.Skills, descriptor => new SkillsPaneViewModel(descriptor, port is null ? null : new SkillsViewModel(port, gate, org)));
        registry.RegisterView<SkillsPaneViewModel>(SkillsPaneView.Create);
    }
}

/// <summary>Hands the Skills pane its server link over the head's endpoint.</summary>
public static class SkillsPaneComposition
{
    /// <summary>
    /// Hands the pane its server link: the Skills routes and the org snapshot, both on the signed-in endpoint. It adds no <see cref="SkillApprovalGate"/>:
    /// only a head with a biometric and an enrolled approval key adds that, and without it the pane says approval must be signed elsewhere.
    /// </summary>
    public static PaneModuleContext WithSkills(this PaneModuleContext context, ServerEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(endpoint);
        var org = context.Get<IOrgSnapshotSource>() ?? HttpOrgSource.Create(endpoint);
        return context
            .With<ISkillsPort>(HttpSkillsClient.Create(endpoint))
            .With<IOrgSnapshotSource>(org);
    }
}
