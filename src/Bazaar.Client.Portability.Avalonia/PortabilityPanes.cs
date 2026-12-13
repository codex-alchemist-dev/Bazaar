using Avalonia.Controls;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Client.Portability;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;
using Bazaar.Server.Portability;

namespace Bazaar.Client.Portability.Avalonia;

/// <summary>
/// What the import wizard pane needs from the head: the host committer, the pipeline-backed wizard, the keys already committed,
/// the source picker and, optionally, the stored-object index. Handed over with <c>PaneModuleContext.With</c>.
/// </summary>
public sealed record PortabilityImportServices(
    IImportCommitter Committer,
    ImportWizard Wizard,
    IReadOnlySet<string> CommittedKeys,
    Func<Task<ImportSource?>> PickSource,
    IExistingObjectIndex? ExistingIndex = null);

/// <summary>
/// The import wizard pane. It wraps the existing <see cref="WizardViewModel"/> when the head supplies <see cref="PortabilityImportServices"/>.
/// Without them it shows an explicit unavailable state and starts no import.
/// </summary>
public sealed class PortabilityImportPaneViewModel : IPaneViewModel
{
    /// <summary>The pane kind this view model is registered under.</summary>
    public const string PaneKind = "bazaar.portability";

    /// <summary>Shown when the head has not supplied the import services.</summary>
    public const string UnavailableText = "Import is not available yet: no import committer is connected to this client.";

    public PortabilityImportPaneViewModel(WizardViewModel? wizard)
    {
        Wizard = wizard;
    }

    public string Kind => PaneKind;

    public string Title => "Import · Portability";

    /// <summary>The wizard, or null when the import services are not connected.</summary>
    public WizardViewModel? Wizard { get; }

    /// <summary>The text of the unavailable state, or null when the wizard is connected.</summary>
    public string? UnavailableMessage => Wizard is null ? UnavailableText : null;
}

/// <summary>Registers the import wizard pane and its palette command.</summary>
public sealed class PortabilityImportPaneModule : IPaneModule, IClientModule
{
    /// <summary>Palette command that opens the import wizard.</summary>
    public const string ImportCommandId = "nav.portability.import";

    /// <summary>The commands this module contributes, with their default mnemonics.</summary>
    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(ImportCommandId, "Import wizard", "portin") { Keywords = ["import"] },
    ];

    /// <summary>The manifest the host checks at load (doc 41 section 8).</summary>
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(typeof(PortabilityImportPaneModule), PortabilityImportPaneViewModel.PaneKind, [PortabilityImportPaneViewModel.PaneKind], ["ui:pane"], Commands.Select(c => c.Id).ToArray());

    public string Id => PortabilityImportPaneViewModel.PaneKind;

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

        PaneCommandBindings.Open(context, ImportCommandId, PortabilityImportPaneViewModel.PaneKind);
        registry.Register(PortabilityImportPaneViewModel.PaneKind, _ => new PortabilityImportPaneViewModel(CreateWizard(context)));
        registry.RegisterView<PortabilityImportPaneViewModel>(pane => pane.Wizard is { } wizard
            ? new ImportWizardView { DataContext = wizard }
            : new TextBlock { Text = pane.UnavailableMessage, TextWrapping = global::Avalonia.Media.TextWrapping.Wrap, Opacity = 0.7 });
    }

    private static WizardViewModel? CreateWizard(PaneModuleContext context) =>
        context.Get<PortabilityImportServices>() is { } s
            ? new WizardViewModel(s.Wizard, s.Committer, s.CommittedKeys, s.PickSource, null, s.ExistingIndex)
            : null;
}

/// <summary>The Portability panes a head ships.</summary>
public static class PortabilityPanes
{
    public static IReadOnlyList<IPaneModule> Modules { get; } = [new PortabilityImportPaneModule()];
}
