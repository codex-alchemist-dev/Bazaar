using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Council;

/// <summary>The Council client module: the pane a head composes to show escalated votes (docs/design/10, Escalation).</summary>
public static class CouncilPanes
{
    /// <summary>The Council pane module, in registration order.</summary>
    public static IReadOnlyList<IPaneModule> Modules { get; } = [new CouncilPaneModule()];
}

/// <summary>
/// Registers the Council pane (<see cref="PaneKinds.Council"/>) and the command that opens it. A head that has an escalation list
/// passes it with <c>PaneModuleContext.With</c>; with none the pane says it is not connected.
/// </summary>
public sealed class CouncilPaneModule : IPaneModule, IClientModule
{
    /// <summary>Palette command that opens the Council pane. The mnemonic is a choice, not from a design doc (docs/design/10 has none).</summary>
    public const string OpenCommandId = "council.open";

    private static readonly ClientCommandContribution _command = new(OpenCommandId, "Council", "council");

    /// <summary>The manifest the host checks at load (doc 41 section 8).</summary>
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(CouncilPaneModule), PaneKinds.Council, [PaneKinds.Council], ["ui:pane"], [OpenCommandId]);

    public string Id => PaneKinds.Council;

    /// <summary>Records the pane kind and its command, as the manifest declares them.</summary>
    public void Register(ClientModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddPaneKind(PaneKinds.Council);
        builder.AddCommand(_command);
    }

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);

        var escalations = context.Get<IReadOnlyList<EscalationCard>>();
        PaneCommandBindings.Open(context, OpenCommandId, PaneKinds.Council);
        registry.Register(PaneKinds.Council, _ => new CouncilPaneViewModel(escalations));
        registry.RegisterView<CouncilPaneViewModel>(CouncilPaneView.Build);
    }
}

/// <summary>The Council pane's view: the status line, then one row per escalation.</summary>
internal static class CouncilPaneView
{
    internal static Control Build(CouncilPaneViewModel pane)
    {
        var body = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
        if (pane.StatusText is { } status)
        {
            var text = new TextBlock { Text = status, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            AutomationProperties.SetName(text, status);
            body.Children.Add(text);
        }

        foreach (var line in pane.Lines)
        {
            var row = new TextBlock { Text = line, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            AutomationProperties.SetName(row, line);
            body.Children.Add(row);
        }

        return body;
    }
}
