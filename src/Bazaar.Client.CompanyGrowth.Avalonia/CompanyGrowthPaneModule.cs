using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Org;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Client.TalentPool;
using Bazaar.Client.TalentPool.Http;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.CompanyGrowth.Avalonia;

/// <summary>
/// Registers the Company growth pane (<see cref="PaneKinds.CompanyGrowth"/>, doc 45 section 1.15b, Client screens) and its two palette
/// commands. The head hands an <see cref="ICompanyGrowthPort"/> through <see cref="PaneModuleContext.With{T}"/>; an
/// <see cref="IPendingToolGrantSource"/> with a <see cref="ToolGrantGate"/> and an <see cref="IOrgSnapshotSource"/> are optional. Without
/// the port the pane shows its not-connected state.
/// </summary>
public sealed class CompanyGrowthPaneModule : IPaneModule, IClientModule
{
    /// <summary>Command id that opens the pane on the add-agent form.</summary>
    public const string AddAgentCommandId = "nav.company.add_agent";

    /// <summary>Command id that opens the pane on the open-chat form.</summary>
    public const string OpenChatCommandId = "nav.company.open_chat";

    /// <summary>The palette commands this module contributes.</summary>
    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(AddAgentCommandId, "Hire an agent", "hire"),
        new(OpenChatCommandId, "Open a chat", "chat"),
    ];

    /// <inheritdoc />
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(CompanyGrowthPaneModule),
        PaneKinds.CompanyGrowth,
        [PaneKinds.CompanyGrowth],
        ["ui:pane"],
        Commands.Select(c => c.Id).ToArray());

    /// <inheritdoc />
    public string Id => PaneKinds.CompanyGrowth;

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

        PaneCommandBindings.Open(context, AddAgentCommandId, PaneKinds.CompanyGrowth);
        PaneCommandBindings.Open(context, OpenChatCommandId, PaneKinds.CompanyGrowth);
        var port = context.Get<ICompanyGrowthPort>();
        var grants = context.Get<IPendingToolGrantSource>();
        var gate = context.Get<ToolGrantGate>();
        var org = context.Get<IOrgSnapshotSource>();
        registry.Register(PaneKinds.CompanyGrowth, descriptor => new CompanyGrowthPaneViewModel(descriptor, port is null ? null : new CompanyGrowthViewModel(port, grants, gate, org)));
        registry.RegisterView<CompanyGrowthPaneViewModel>(CompanyGrowthPaneView.Create);
    }
}

/// <summary>Hands the Company growth pane its server link over the head's endpoint.</summary>
public static class CompanyGrowthPaneComposition
{
    /// <summary>
    /// Hands the pane its server link: the growth routes, the pending tool-grant list and the org snapshot, all on the signed-in endpoint.
    /// It adds no <see cref="ToolGrantGate"/>: only a head with a biometric and an enrolled approval key adds that, and without it a hire that
    /// asks for tools stops at a plain notice.
    /// </summary>
    public static PaneModuleContext WithCompanyGrowth(this PaneModuleContext context, ServerEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(endpoint);
        return context
            .With<ICompanyGrowthPort>(HttpCompanyGrowthClient.Create(endpoint))
            .With<IPendingToolGrantSource>(HttpToolGrantClient.Create(endpoint))
            .With<IOrgSnapshotSource>(HttpOrgSource.Create(endpoint));
    }
}
