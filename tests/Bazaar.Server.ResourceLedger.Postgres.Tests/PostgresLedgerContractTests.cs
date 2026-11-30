using Bazaar.Server.ResourceLedger.Tests;
using Bazaar.Testing.Postgres;
using Cdax.Core;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.ResourceLedger.Postgres.Tests;

/// <summary>
/// Runs the shared <see cref="ResourceLedgerContractTests"/> against the durable ledger over PostgreSQL. A new class instance (and so a
/// new migrated database) is made per test. The queue test skips, because the queue table (doc 74 section 6.5, migration 0003) is not
/// written, and it says so in the run output.
/// </summary>
public sealed class PostgresResourceLedgerContractTests : ResourceLedgerContractTests, IAsyncLifetime
{
    private PgTestDatabase? _db;

    /// <inheritdoc />
    protected override bool SupportsQueue => false;

    /// <inheritdoc />
    public async ValueTask InitializeAsync() => _db = await LedgerDatabase.OpenAsync(TestContext.Current.CancellationToken);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_db is not null)
        {
            await _db.DisposeAsync();
        }
    }

    /// <inheritdoc />
    protected override LedgerHarness Create(LedgerPolicy? policy = null, IForceReleaseGate? gate = null, IEnumerable<ILeaseHolder>? holders = null)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
        var audit = new RecordingAuditLog();
        var ledger = new PostgresResourceLedger(_db!.DataSource, clock, new FixedLedgerPolicy(policy), audit, holders, gate);
        return new LedgerHarness(ledger, ledger, clock, audit);
    }
}
