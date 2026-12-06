using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.HardwareProbe;

/// <summary>
/// Registers the Hardware pane (docs/design/74 section 5.6) and its command (<c>hw</c>). The module is optional, so it is off unless the head
/// enables it. A head hands in a <see cref="ClientHardwareProbe"/> through <c>PaneModuleContext.With</c>; without one the pane says it is not
/// connected and probes nothing.
/// </summary>
public sealed class HardwarePaneModule : IPaneModule, IClientModule
{
    /// <summary>Optional module: a head lists it only when the company's module list names it.</summary>
    public const bool EnabledByDefault = false;

    public const string OpenCommandId = "nav.hardware";

    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(OpenCommandId, "Hardware", "hw"),
    ];

    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(HardwarePaneModule), PaneKinds.Hardware, [PaneKinds.Hardware], ["ui:pane"], Commands.Select(c => c.Id).ToArray(), enabledByDefault: EnabledByDefault);

    public string Id => PaneKinds.Hardware;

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

        PaneCommandBindings.Open(context, OpenCommandId, PaneKinds.Hardware);
        var probe = context.Get<ClientHardwareProbe>();
        var time = context.Get<TimeProvider>();
        registry.Register(PaneKinds.Hardware, d => new HardwarePaneViewModel(probe, time, string.IsNullOrWhiteSpace(d.Title) ? null : d.Title));
        registry.RegisterView<HardwarePaneViewModel>(HardwarePaneView.Create);
    }
}
