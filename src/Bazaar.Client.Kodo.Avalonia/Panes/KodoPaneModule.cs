using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Kodo.Panes;

/// <summary>
/// Registers the Kodo monitor panes: Status and Fleet (doc 46 section 2, "a monitor pane in every client"). Both read the one
/// <see cref="KodoStreamSession"/> the head owns. With no stream feed attached the session has nothing, so the panes say
/// <c>unobserved</c> rather than healthy (doc 46 section 8.3); a head that has the Kodo stream feeds the same session.
/// </summary>
public sealed class KodoPaneModule(KodoStreamSession session, IKodoPermissions permissions, TimeProvider time) : IPaneModule
{
    /// <summary>A module with a fresh session, the view-only permissions and the system clock.</summary>
    public KodoPaneModule()
        : this(new KodoStreamSession(TimeProvider.System), new KodoViewOnlyPermissions(), TimeProvider.System)
    {
    }

    public string Id => "kodo";

    /// <summary>The stream session both panes read; a head feeds it from the Kodo stream.</summary>
    public KodoStreamSession Session { get; } = session ?? throw new ArgumentNullException(nameof(session));

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);

        registry.Register(PaneKinds.KodoStatus, _ => new KodoStatusPane(new KodoStatusPaneViewModel(Session, permissions)));
        registry.RegisterView<KodoStatusPane>(pane => new KodoStatusView(pane.Model));
        registry.Register(PaneKinds.KodoFleet, _ => new KodoFleetPane(new KodoFleetPaneViewModel(time, permissions)));
        registry.RegisterView<KodoFleetPane>(pane => new KodoFleetView(pane.Model));
    }
}

/// <summary>The Kodo monitor client module: the pane modules a head composes (doc 46 section 14).</summary>
public static class KodoPanes
{
    /// <summary>The Kodo Status and Fleet panes, in one module.</summary>
    public static IReadOnlyList<IPaneModule> Modules { get; } = [new KodoPaneModule()];
}
