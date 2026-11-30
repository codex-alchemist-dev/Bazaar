namespace Bazaar.Server.ReaderSessions;

/// <summary>
/// The gateway route feature routes (mail triage, GitHub issue and pull-request triage) use for their reader sessions. The agent's
/// model policy still gates it (doc 05), so a route the agent may not use fails the session and nothing is stored. The operator sets it
/// with <c>Bazaar:ReaderSessions:ModelRoute</c> (configurability rule, DECISIONS-LOG round 13).
/// </summary>
/// <param name="ModelRoute">A route name or model id. The default <c>reader</c> is a route name the operator creates.</param>
public sealed record ReaderRouteSettings(string ModelRoute = ReaderRouteSettings.DefaultRoute)
{
    /// <summary>The configuration key.</summary>
    public const string ConfigurationKey = "Bazaar:ReaderSessions:ModelRoute";

    /// <summary>The shipped default route name.</summary>
    public const string DefaultRoute = "reader";
}
