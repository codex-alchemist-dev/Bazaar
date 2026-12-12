namespace Bazaar.Client.Tui.Dashboard;

/// <summary>
/// What a full-screen head needs to run the resident dashboard (doc 58 4c): the ports, the sign-in, the clock and the operator's
/// refresh setting. <paramref name="RefreshSeconds"/> is the raw <c>Bazaar:Tui:RefreshSeconds</c> (null when unset); the head clamps it.
/// <paramref name="ActionsFactory"/> builds the write actions over the head's own widgets; null keeps the screens read-only.
/// </summary>
public sealed record FullScreenDashboardRequest(
    OpsPorts Ports,
    OpsSignIn SignIn,
    TimeProvider Clock,
    int? RefreshSeconds = null,
    Func<IPromptWidgets, OpsActions?>? ActionsFactory = null);

/// <summary>Runs the full-screen dashboard and returns the program's exit code (the codes of <see cref="DashboardShell.RunAsync"/>).</summary>
public delegate Task<int> FullScreenDashboardFactory(FullScreenDashboardRequest request, CancellationToken ct);
