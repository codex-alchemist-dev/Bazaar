using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.GcMetadata.Tests;

public class DmOwnerReadAuditTests
{
    private static readonly Guid _dm = Guid.NewGuid();
    private static readonly Guid _alice = Guid.NewGuid();
    private static readonly Guid _bob = Guid.NewGuid();
    private static readonly Guid _owner = Guid.NewGuid();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeDirectory : IDmDirectory
    {
        public Task<DmInfo?> FindAsync(Guid gcId, CancellationToken ct) =>
            Task.FromResult(gcId == _dm ? new DmInfo(_dm, [_alice, _bob]) : null);
    }

    private sealed class FakeLedger : IGcAccessRequestStore
    {
        public Task<IReadOnlyList<GcAccessRequestRecord>> ListAsync(Guid gcId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<GcAccessRequestRecord>>([]);

        public Task<IReadOnlyList<GcAccessRequestRecord>> ListPendingAsync(Guid gcId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<GcAccessRequestRecord>>([]);

        public Task<GcAccessRequestRecord?> GetAsync(Guid requestId, CancellationToken ct) => Task.FromResult<GcAccessRequestRecord?>(null);

        public Task<Guid> CreateAsync(Guid gcId, Guid requester, CancellationToken ct) =>
            throw new NotSupportedException("The owner read does not create access requests.");

        public Task<bool> ResolveAsync(Guid requestId, GcAccessDecision decision, Guid decidedBy, DateTimeOffset at, CancellationToken ct) =>
            throw new NotSupportedException("The owner read does not resolve access requests.");

        public Task SetDecidedSeqAsync(Guid requestId, long seq, CancellationToken ct) =>
            throw new NotSupportedException("The owner read does not set decided seqs.");

        public Task<bool> RevokeAsync(Guid requestId, Guid revokedBy, DateTimeOffset at, CancellationToken ct) =>
            throw new NotSupportedException("The owner read does not revoke access requests.");
    }

    private sealed class FakeEvents : IDmAccessEvents
    {
        public Task<long> AppendAsync(Guid gcId, string kind, Guid requestId, Guid requester, Guid actor, CancellationToken ct) =>
            throw new NotSupportedException("The owner read does not append access events.");
    }

    private sealed class FakeWriter : IGcLogWriter
    {
        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct) =>
            throw new NotSupportedException("The owner read does not write to the GC log.");

        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) =>
            throw new NotSupportedException("The owner read does not write to the GC log.");
    }

    private sealed class FakeAudit : IAuditLog
    {
        public readonly List<AuditEntry> Entries = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            Entries.Add(e);
            return Task.CompletedTask;
        }
    }

    private static (DmOwnerReadAudit Audit, FakeAudit Log) Rig()
    {
        var log = new FakeAudit();
        var authorizer = new DmAccessService(new FakeDirectory(), new FakeLedger(), new FakeEvents(), log, null,
            new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero)));
        return (new DmOwnerReadAudit(authorizer), log);
    }

    [Fact]
    public async Task An_owner_read_of_a_dm_the_owner_is_not_in_writes_one_dm_owner_read_entry()
    {
        var (audit, log) = Rig();
        var owner = new GcPrincipal(_owner, PrincipalKind.Owner, "owner");

        await audit.RecordOwnerReadAsync(_dm, owner, Ct);

        var entry = Assert.Single(log.Entries);
        Assert.Equal("dm.owner_read", entry.Kind);
        Assert.Equal(_owner.ToString("D"), entry.Actor);
        Assert.Contains(_dm.ToString("D"), entry.Payload);
    }

    [Fact]
    public async Task A_gc_that_is_not_a_dm_throws_and_writes_no_audit_entry()
    {
        var (audit, log) = Rig();
        var owner = new GcPrincipal(_owner, PrincipalKind.Owner, "owner");
        var notADm = Guid.NewGuid();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => audit.RecordOwnerReadAsync(notADm, owner, Ct).AsTask());

        Assert.Contains(notADm.ToString("D"), ex.Message);
        Assert.Empty(log.Entries);
    }

    [Fact]
    public void The_component_registers_the_owner_read_audit_over_the_dm_authorizer()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IDmDirectory>(new FakeDirectory());
        services.AddSingleton<IGcAccessRequestStore>(new FakeLedger());
        services.AddSingleton<IDmAccessEvents>(new FakeEvents());
        services.AddSingleton<IGcLogWriter>(new FakeWriter());
        services.AddSingleton<IAuditLog>(new FakeAudit());
        new GcMetadataComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();

        var port = sp.GetRequiredService<IGcOwnerReadAudit>();

        Assert.IsType<DmOwnerReadAudit>(port);
    }
}
