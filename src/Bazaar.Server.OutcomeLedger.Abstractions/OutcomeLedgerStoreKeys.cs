namespace Bazaar.Server.OutcomeLedger.Abstractions;

/// <summary>
/// Service keys for the ledger's store registrations. The neutral module registers its in-memory store under <see cref="InMemory"/>,
/// so a provider can fall back to it without referencing the neutral implementation project.
/// </summary>
public static class OutcomeLedgerStoreKeys
{
    /// <summary>The neutral in-memory <see cref="IOutcomeLedgerStore"/>.</summary>
    public const string InMemory = "outcome-ledger.in-memory";
}
