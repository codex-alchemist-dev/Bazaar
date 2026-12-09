using Bazaar.Server.ColumnSeal;
using Bazaar.Server.Identity.Kek;

namespace Bazaar.Server.CredentialBroker.Postgres.Tests;

/// <summary>A column sealer over an in-memory DEK store and a throw-away file KEK, for the stores that seal their columns.</summary>
internal static class BrokerSeal
{
    /// <summary>One sealer for the whole run, so a second store instance (a restarted host) opens what the first sealed.</summary>
    public static ColumnSealer Shared { get; } = NewSealer();

    public static ColumnSealer NewSealer() =>
        new(new InMemoryColumnDekStore(FileKekProvider.Open(Path.Combine(Path.GetTempPath(), "broker-seal-" + Guid.NewGuid().ToString("N"), "kek.bin"))));
}
