using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.IssueFiler;

/// <summary>
/// Registers the Issue Filer Holds pane (docs/design/70 section 12, component <c>issue-filer-pane</c>) and its command (<c>iholds</c>, a
/// mnemonic, never a Ctrl chord). The module is optional, so it is off unless the head enables it. A head hands in an
/// <see cref="IIssueFilerPort"/> through <c>PaneModuleContext.With</c>; without one the pane says it is not connected and decides nothing.
/// The Filed Issues, Consent and Ledger views are not built yet.
/// </summary>
public sealed class IssueFilerPaneModule : IPaneModule, IClientModule
{
    /// <summary>Optional module: a head lists it only when the company's module list names it.</summary>
    public const bool EnabledByDefault = false;

    /// <summary>The component name in doc 70 section 12.</summary>
    public const string ComponentId = "issue-filer-pane";

    /// <summary>The manifest id: a dotted name, as the manifest validator requires.</summary>
    public const string ModuleId = "bazaar." + ComponentId;

    public const string OpenHoldsCommandId = "nav.issue-filer.holds";

    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(OpenHoldsCommandId, "Issue holds", "holds") { Keywords = ["iholds"] },
    ];

    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(IssueFilerPaneModule), ModuleId, [PaneKinds.IssueFilerHolds], ["ui:pane"], Commands.Select(c => c.Id).ToArray(), enabledByDefault: EnabledByDefault);

    public string Id => ModuleId;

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

        PaneCommandBindings.Open(context, OpenHoldsCommandId, PaneKinds.IssueFilerHolds);
        var port = context.Get<IIssueFilerPort>();
        registry.Register(PaneKinds.IssueFilerHolds, d => new IssueFilerPaneViewModel(port, string.IsNullOrWhiteSpace(d.Title) ? null : d.Title));
        registry.RegisterView<IssueFilerPaneViewModel>(IssueFilerPaneView.Create);
    }
}
