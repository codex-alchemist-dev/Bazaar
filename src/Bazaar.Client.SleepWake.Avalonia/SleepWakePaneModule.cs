using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.SleepWake;

/// <summary>
/// Registers the Sleep-wake Monitor sub-view (docs/design/75 WP15) and its command (<c>ksleep</c>, next to the Kodo Monitor mnemonics). The
/// module is optional, so it is off unless the head enables it. A head hands in an <see cref="ISleepWakeFeed"/> through
/// <c>PaneModuleContext.With</c>; without one the sub-view says it is not connected.
/// </summary>
public sealed class SleepWakePaneModule : IPaneModule, IClientModule
{
    /// <summary>Optional module: a head lists it only when the company's module list names it.</summary>
    public const bool EnabledByDefault = false;

    public const string OpenCommandId = "nav.sleep-wake";

    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(OpenCommandId, "Sleep and wake", "ksleep"),
    ];

    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(SleepWakePaneModule), PaneKinds.SleepWake, [PaneKinds.SleepWake], ["ui:pane"], Commands.Select(c => c.Id).ToArray(), enabledByDefault: EnabledByDefault, softDependsOn: [PaneKinds.Watchdog, PaneKinds.KodoStatus]);

    public string Id => PaneKinds.SleepWake;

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

        PaneCommandBindings.Open(context, OpenCommandId, PaneKinds.SleepWake);
        var feed = context.Get<ISleepWakeFeed>();
        registry.Register(PaneKinds.SleepWake, d => new SleepWakePaneViewModel(feed, string.IsNullOrWhiteSpace(d.Title) ? null : d.Title));
        registry.RegisterView<SleepWakePaneViewModel>(SleepWakePaneView.Create);
    }
}
