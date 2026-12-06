using System.Data;
using System.Data.Common;
using System.Text.Json;
using Bazaar.Server.Biometric;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.DeviceEnrolment.Postgres.Tests;

/// <summary>The enrolment's audit row, proved without a database: a fake transactional log records the call and the transaction it got.</summary>
public sealed class EnrolmentAuditAppendTests
{
    private static readonly DateTimeOffset _at = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_enrolment_row_is_appended_on_the_supplied_transaction_with_kind_actor_and_canonical_payload()
    {
        var human = Guid.NewGuid();
        var device = Guid.NewGuid();
        var enrolment = Guid.NewGuid();
        var log = new FakeTransactionalAuditLog();
        using var conn = new FakeConnection();
        using var tx = new FakeTransaction(conn);
        var commit = new EnrolmentCommit(human, device, DeviceClass.Windows, [1], null, [2],
            new BiometricCredential([3], human, device.ToString("D"), [4], 0, new HashSet<BiometricFactor> { BiometricFactor.Fingerprint }, Revoked: false),
            _at);

        await PostgresEnrolmentStore.AppendAuditAsync(log, conn, tx, commit, enrolment, TestContext.Current.CancellationToken);

        var call = Assert.Single(log.Calls);
        Assert.Same(conn, call.Conn);
        Assert.Same(tx, call.Tx);
        Assert.Equal(_at, call.Entry.Ts);
        Assert.Equal(human.ToString("D"), call.Entry.Actor);
        Assert.Equal("approval_key.enrolled", call.Entry.Kind);
        Assert.Equal(
            "{\"device_id\":\"" + device.ToString("D") + "\",\"enrolment_id\":\"" + enrolment.ToString("D") + "\"}",
            call.Entry.Payload);
        using var doc = JsonDocument.Parse(call.Entry.Payload);
        Assert.Equal(["device_id", "enrolment_id"], doc.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Empty(log.PlainAppends);
    }

    [Fact]
    public async Task A_failing_audit_append_propagates_so_the_caller_can_roll_back()
    {
        var log = new FakeTransactionalAuditLog { Fail = true };
        using var conn = new FakeConnection();
        using var tx = new FakeTransaction(conn);
        var commit = new EnrolmentCommit(Guid.NewGuid(), Guid.NewGuid(), DeviceClass.Linux, [1], null, [2],
            new BiometricCredential([3], Guid.NewGuid(), "d", [4], 0, new HashSet<BiometricFactor>(), Revoked: false), _at);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PostgresEnrolmentStore.AppendAuditAsync(log, conn, tx, commit, Guid.NewGuid(), TestContext.Current.CancellationToken));
    }

    private sealed record Call(DbConnection Conn, DbTransaction Tx, AuditEntry Entry);

    private sealed class FakeTransactionalAuditLog : ITransactionalAuditLog
    {
        public List<Call> Calls { get; } = [];
        public List<AuditEntry> PlainAppends { get; } = [];
        public bool Fail { get; init; }

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            PlainAppends.Add(e);
            return Task.CompletedTask;
        }

        public Task AppendInTransactionAsync(DbConnection conn, DbTransaction tx, AuditEntry e, CancellationToken ct = default)
        {
            if (Fail)
                throw new InvalidOperationException("audit down");
            Calls.Add(new Call(conn, tx, e));
            return Task.CompletedTask;
        }
    }

    /// <summary>A connection that is never opened: the fake log only needs an object to hand back.</summary>
    private sealed class FakeConnection : DbConnection
    {
        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string ConnectionString { get => string.Empty; set { } }
        public override string Database => string.Empty;
        public override string DataSource => string.Empty;
        public override string ServerVersion => string.Empty;
        public override ConnectionState State => ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        public override void Close() { }
        public override void Open() => throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => throw new NotSupportedException();
    }

    private sealed class FakeTransaction(DbConnection connection) : DbTransaction
    {
        protected override DbConnection DbConnection => connection;
        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;
        public override void Commit() => throw new NotSupportedException();
        public override void Rollback() => throw new NotSupportedException();
    }
}
