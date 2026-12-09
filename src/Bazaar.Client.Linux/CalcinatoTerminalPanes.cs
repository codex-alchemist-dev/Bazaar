using System.Text.Json;
using Bazaar.Client.Calcinato.Abstractions;
using Bazaar.Client.Calcinato.Avalonia;
using Bazaar.Client.Calcinato.Pty;
using Bazaar.Client.Calcinato.Session;
using Bazaar.Client.Calcinato.Sources;
using Bazaar.Client.Core;
using Bazaar.Client.Core.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Linux;

/// <summary>Composes the Calcinato terminal pane into this head's pane registry (doc 55, section 5.4).</summary>
public static class CalcinatoTerminalPanes
{
    /// <summary>
    /// The session manager for this head: the Unix PTY backend. Remote attach goes through <paramref name="remote"/>, the server terminal hub
    /// of <c>ServerTerminalConnection</c>; with none (no server configured) it stays unavailable.
    /// </summary>
    /// <param name="remote">The hub for server terminals, or null when this head has no server connection.</param>
    public static TerminalSessionManager CreateSessions(ITerminalWireHub? remote = null) =>
        new(new TerminalHost(CreateBackend(), remote ?? new UnavailableRemoteTerminalHub()), TimeProvider.System);

    /// <summary>The Unix PTY on Linux; this head's own OS check, moved here from the neutral PTY project.</summary>
    private static IPtyBackend CreateBackend() =>
        OperatingSystem.IsLinux() ? new UnixPtyBackend() : new UnsupportedPtyBackend();

    /// <summary>
    /// Composes <paramref name="modules"/> with the session manager and clock in the context, then registers the terminal
    /// control as the view of the terminal pane.
    /// </summary>
    /// <param name="viewFactory">Builds the generic fallback view and the title chrome.</param>
    /// <param name="modules">The pane modules the head ships, including <c>CalcinatoPanes.Modules</c>.</param>
    /// <param name="context">The head's context (tiles, report). The terminal services are added to it.</param>
    /// <param name="sessions">The session manager the terminal pane follows.</param>
    public static PaneRegistry Compose(IEnumerable<IPaneModule> modules, PaneModuleContext context, TerminalSessionManager sessions)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(sessions);

        var registry = PaneRegistry.Compose(modules, context.With(sessions).With(TimeProvider.System));
        TerminalPaneViews.Register(registry);
        return registry;
    }

    /// <summary>
    /// Shows a terminal pane in <paramref name="window"/> (the <c>--terminal</c> launch flag): opens one local shell when
    /// the manager has none, then draws the terminal pane from a registry holding the Calcinato module.
    /// </summary>
    /// <param name="window">The head's main window. Its content is replaced by the pane.</param>
    /// <param name="sessions">The session manager the pane follows.</param>
    public static void ShowTerminal(MainWindow window, TerminalSessionManager sessions)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(sessions);

        if (sessions.SupportsLocal && sessions.Sessions.Count == 0)
        {
            sessions.OpenLocal();
        }

        var registry = Compose(Bazaar.Client.Calcinato.Panes.CalcinatoPanes.Modules, new PaneModuleContext(), sessions);
        window.ShowPanes([new PaneDescriptor(PaneKinds.Terminal, "Terminal", string.Empty, JsonElement.Parse("{}"))], registry);
    }
}
