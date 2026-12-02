using System.Text.Json;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Commands;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;

namespace Bazaar.Client.TimeMachine;

/// <summary>
/// The Time Machine client module (doc 26 section 4, doc 40): the replay scrubber pane and its palette command.
/// A head adds <see cref="Pane"/> to its pane modules, hands the head's <see cref="IReplayClient"/> over with
/// <c>PaneModuleContext.With</c>, and lists <see cref="OpenCommand"/> among its local commands.
/// </summary>
public sealed class TimeMachineModule : IClientModule
{
    /// <summary>Module id, from doc 40 (the replay scrubber lives in <c>Bazaar.Client.TimeMachine</c>).</summary>
    public const string ModuleId = "bazaar.time-machine";

    /// <summary>Palette command id. The head opens the scrubber pane when it runs.</summary>
    public const string OpenCommandId = "bazaar.replay.open";

    /// <summary>Setting key for the install default view, owned by the server (doc 26, settings table).</summary>
    public const string DefaultViewSetting = "replay.default_view";

    public ModuleManifest Manifest { get; } = new(
        Id: ModuleId,
        Version: "0.1.0",
        ContractVersion: 1,
        PaneKinds: [ReplayScrubberViewModel.PaneKind],
        Commands: [OpenCommandId],
        SettingKeys: [DefaultViewSetting],
        Capabilities: ["wire:gc.history", "ui:pane"],
        Isolation: ModuleIsolation.InProcessCompiled,
        Host: new HostRequirements(HostRequirements.CurrentSchemaVersion, ["windows", "linux", "android"], ["x64", "arm64"], []));

    /// <summary>The pane module for <c>PaneRegistry.Compose</c>.</summary>
    public static IPaneModule Pane { get; } = new ReplayScrubberPaneModule();

    /// <summary>
    /// The palette command. Keyboard-first: the mnemonic is plain letters, chorded on Enter, with no Ctrl shortcut.
    /// </summary>
    public static Command OpenCommand { get; } = new(
        OpenCommandId,
        "Open replay scrubber",
        "replay",
        ["history", "time machine", "rewind", "scrub", "fork"],
        CommandSource.Local);

    public void Register(ClientModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.AddPaneKind(ReplayScrubberViewModel.PaneKind);
        builder.AddCommand(OpenCommandId);
    }
}

/// <summary>
/// Registers the replay scrubber pane (<see cref="ReplayScrubberViewModel.PaneKind"/>) and its palette command. A palette open
/// carries no GC, so it shows the not-connected state instead of a generic tree.
/// </summary>
public sealed class ReplayScrubberPaneModule : IPaneModule, IClientModule
{
    /// <summary>The manifest the host checks at load (doc 41 section 8). The same one the module declares on its own.</summary>
    public ModuleManifest Manifest { get; } = new TimeMachineModule().Manifest;

    public string Id => ReplayScrubberViewModel.PaneKind;

    /// <summary>Records the pane kind and the palette command, as the manifest declares them.</summary>
    public void Register(ClientModuleBuilder builder) => new TimeMachineModule().Register(builder);

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);

        PaneCommandBindings.Open(context, TimeMachineModule.OpenCommandId, ReplayScrubberViewModel.PaneKind);
        var client = context.Get<IReplayClient>();
        // No durable preference store exists in Client.Abstractions yet: without one handed over, the override lasts the session.
        var preferences = context.Get<IReplayPreferences>() ?? new InMemoryReplayPreferences();
        registry.Register(ReplayScrubberViewModel.PaneKind, descriptor => descriptor.Model.ValueKind == JsonValueKind.Object && descriptor.Model.EnumerateObject().Any()
            ? ReplayScrubberViewModel.FromModel(descriptor.Model, client, preferences)
            : ReplayScrubberViewModel.NotConnected(preferences));
        registry.RegisterView<ReplayScrubberViewModel>(vm => ReplayScrubberView.Build(vm));
    }
}

/// <summary>The Time Machine panes a head ships. The replay pane needs a head-supplied <see cref="IReplayClient"/>; none is bound yet.</summary>
public static class TimeMachinePanes
{
    public static IReadOnlyList<IPaneModule> Modules { get; } = [TimeMachineModule.Pane];
}
