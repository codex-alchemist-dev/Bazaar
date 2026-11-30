using Bazaar.Client.Calcinato.Abstractions;
using Bazaar.Client.Calcinato.Avalonia;
using Bazaar.Client.Calcinato.Pty;
using Bazaar.Client.Calcinato.Session;
using Bazaar.Client.Calcinato.Sources;
using Bazaar.Client.Panes.Abstractions;

namespace Bazaar.Client.Windows;

/// <summary>Composes the Calcinato terminal pane into this head's pane registry (doc 55, section 5.4).</summary>
public static class CalcinatoTerminalPanes
{
    /// <summary>
    /// The session manager for this head: the ConPTY backend. Remote attach goes through <paramref name="remote"/>, the server terminal hub
    /// of <c>ServerTerminalConnection</c>; with none (no server configured) it stays unavailable.
    /// </summary>
    /// <param name="remote">The hub for server terminals, or null when this head has no server connection.</param>
    public static TerminalSessionManager CreateSessions(ITerminalWireHub? remote = null) =>
        new(new TerminalHost(CreateBackend(), remote ?? new UnavailableRemoteTerminalHub()), TimeProvider.System);

    /// <summary>ConPTY on Windows 10 build 17763 or later; this head's own OS check, moved here from the neutral PTY project.</summary>
    private static IPtyBackend CreateBackend() =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) ? new ConPtyBackend() : new UnsupportedPtyBackend();

    /// <summary>Adds the session manager and the clock the terminal pane module reads to <paramref name="context"/>.</summary>
    /// <param name="context">The head's context. It is returned with the terminal services added.</param>
    /// <param name="sessions">The session manager the terminal pane follows.</param>
    public static PaneModuleContext AddServices(PaneModuleContext context, TerminalSessionManager sessions)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(sessions);

        return context.With(sessions).With(TimeProvider.System);
    }

    /// <summary>Registers the terminal control as the view of the terminal pane on the composed registry.</summary>
    /// <param name="registry">The registry the head composed with <c>CalcinatoPanes.Modules</c>.</param>
    public static void RegisterView(PaneRegistry registry) => TerminalPaneViews.Register(registry);

    /// <summary>
    /// Composes <paramref name="modules"/> with the session manager and clock in the context, then registers the terminal
    /// control as the view of the terminal pane.
    /// </summary>
    /// <param name="viewFactory">Builds the generic fallback view and the title chrome.</param>
    /// <param name="modules">The pane modules the head ships, including <c>CalcinatoPanes.Modules</c>.</param>
    /// <param name="context">The head's context. The terminal services are added to it.</param>
    /// <param name="sessions">The session manager the terminal pane follows.</param>
    public static PaneRegistry Compose(IEnumerable<IPaneModule> modules, PaneModuleContext context, TerminalSessionManager sessions)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(sessions);

        var registry = PaneRegistry.Compose(modules, context.With(sessions).With(TimeProvider.System));
        TerminalPaneViews.Register(registry);
        return registry;
    }
}
