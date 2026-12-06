namespace Bazaar.Server.OutcomeLedger.Abstractions;

/// <summary>
/// Service keys for the ledger's store registrations. The neutral module registers its fail-closed Unavailable store under
/// <see cref="Fallback"/>, so a provider can fall back to it without referencing the neutral implementation project.
/// </summary>
public static class OutcomeLedgerStoreKeys
{
    /// <summary>The neutral fail-closed <see cref="IOutcomeLedgerStore"/> used when no database is bound (no in-memory fallback, owner 2026-12-06).</summary>
    public const string Fallback = "outcome-ledger.fallback";
}
