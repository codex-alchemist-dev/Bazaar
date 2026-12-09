namespace Bazaar.Setup.Naming;

/// <summary>
/// The outcome and the plain line of an apply that the gate stopped. They live in the neutral naming project so the server's
/// orchestrator (which produces them) and the installer TUI (which renders them) share one wording without referencing each other.
/// </summary>
public static class SetupApplyUnavailable
{
    /// <summary>The outcome for an apply that the gate stopped. Scripts read it from the JSON document.</summary>
    public const string Outcome = "apply_unavailable";

    /// <summary>The one plain line an unavailable apply prints. It names the missing store and the adapter that provides it.</summary>
    public const string Message =
        "apply is unavailable: no durable audit store is reachable (doc 15 audit_log); set BAZAAR__HOST__DATABASECONNECTIONREFERENCE to an env: or file: reference for a migrated database";
}
