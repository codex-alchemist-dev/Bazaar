using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Reimport;

/// <summary>
/// Registers the Re-import pane (docs/design/76 section 7) and its command (<c>reim</c>, a mnemonic, never a Ctrl chord). The module is
/// optional, so it is off unless the head enables it. A head hands in an <see cref="IReimportPort"/> through <c>PaneModuleContext.With</c>;
/// without one the pane says it is not connected and decides nothing.
/// </summary>
public sealed class ReimportPaneModule : IPaneModule, IClientModule
{
    /// <summary>Optional module: a head lists it only when the company's module list names it.</summary>
    public const bool EnabledByDefault = false;

    public const string OpenCommandId = "nav.reimport";

    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(OpenCommandId, "Re-import review", "reim"),
    ];

    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(ReimportPaneModule), PaneKinds.Reimport, [PaneKinds.Reimport], ["ui:pane"], Commands.Select(c => c.Id).ToArray(), enabledByDefault: EnabledByDefault);

    public string Id => PaneKinds.Reimport;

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

        PaneCommandBindings.Open(context, OpenCommandId, PaneKinds.Reimport);
        var port = context.Get<IReimportPort>();
        registry.Register(PaneKinds.Reimport, d => new ReimportPaneViewModel(port, string.IsNullOrWhiteSpace(d.Title) ? null : d.Title));
        registry.RegisterView<ReimportPaneViewModel>(ReimportPaneView.Create);
    }
}
