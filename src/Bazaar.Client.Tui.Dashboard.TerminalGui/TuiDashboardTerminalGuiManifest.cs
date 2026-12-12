using Cdax.Core;

namespace Bazaar.Client.Tui.Dashboard.TerminalGui;

/// <summary>
/// The manifest of the Terminal.Gui head of the resident dashboard (doc 58 4c). It is a client module: it adds nothing to the server,
/// and the program that uses it (<c>bazaar-tui</c>) falls back to the text path when it is absent.
/// </summary>
public static class TuiDashboardTerminalGuiManifest
{
    public static ComponentManifest Definition { get; } = new(
        Id: "tui-dashboard-terminalgui",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:server-tui-fullscreen"],
        SoftDependsOn: [],
        Description: "Draws the server dashboard full-screen on Terminal.Gui.",
        Tags: ["client", "tui"]);
}
