using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Client.Presence.Abstractions;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Presence;

/// <summary>The Presence client module: the pane a head composes to list the agents' presence.</summary>
public static class PresencePanes
{
    /// <summary>The Presence pane module, in registration order.</summary>
    public static IReadOnlyList<IPaneModule> Modules { get; } = [new PresencePaneModule()];
}

/// <summary>
/// Registers the Presence pane (<see cref="PaneKinds.Presence"/>) and the command that opens it. A head that runs a
/// <see cref="PresenceReceiver"/> passes it with <c>PaneModuleContext.With</c>; with none the pane says it is not connected.
/// </summary>
public sealed class PresencePaneModule : IPaneModule, IClientModule
{
    /// <summary>Palette command that opens the Presence pane. The mnemonic is a choice, not from a design doc (docs/design/23 has none).</summary>
    public const string OpenCommandId = "presence.open";

    private static readonly ClientCommandContribution _command = new(OpenCommandId, "Presence", "presence");

    /// <summary>The manifest the host checks at load (doc 41 section 8).</summary>
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(PresencePaneModule), PaneKinds.Presence, [PaneKinds.Presence], ["ui:pane"], [OpenCommandId]);

    public string Id => PaneKinds.Presence;

    /// <summary>Records the pane kind and its command, as the manifest declares them.</summary>
    public void Register(ClientModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddPaneKind(PaneKinds.Presence);
        builder.AddCommand(_command);
    }

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);

        var view = context.Get<IAgentPresenceView>();
        PaneCommandBindings.Open(context, OpenCommandId, PaneKinds.Presence);
        registry.Register(PaneKinds.Presence, _ => new PresencePaneViewModel(view));
        registry.RegisterView<PresencePaneViewModel>(PresencePaneView.Build);
    }
}

/// <summary>The Presence pane's view: the status line, then one row per agent using the chip's label text.</summary>
internal static class PresencePaneView
{
    internal static Control Build(PresencePaneViewModel pane)
    {
        var body = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
        if (pane.StatusText is { } status)
        {
            var text = new TextBlock { Text = status, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetName(text, status);
            body.Children.Add(text);
        }

        foreach (var row in pane.Rows)
        {
            var line = $"{row.AgentId:D}: {PresenceChipAdornment.Describe(row)}";
            var block = new TextBlock { Text = line, Tag = row.Presence, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetName(block, line);
            body.Children.Add(block);
        }

        return body;
    }
}
