using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.GcMetadata.Tests;

public class DmAccessServiceTests
{
    private static readonly Guid _gc = Guid.NewGuid();
    private static readonly DmActor _alice = new(Guid.NewGuid(), PrincipalKind.Human);
    private static readonly DmActor _bob = new(Guid.NewGuid(), PrincipalKind.Agent);
    private static readonly DmActor _owner = new(Guid.NewGuid(), PrincipalKind.Owner);
    private static readonly DmActor _carol = new(Guid.NewGuid(), PrincipalKind.Human);
    private static readonly DmActor _agent = new(Guid.NewGuid(), PrincipalKind.Agent);

    private sealed class Rig
    {
        public readonly InMemoryAccessRequestStore Ledger = new();
        public readonly FakeEvents Events = new();
        public readonly FakeAudit Audit = new();
        public readonly DmAccessService Service;

        public Rig(DmAccessOptions? options = null) =>
            Service = new DmAccessService(new FakeDirectory(), Ledger, Events, Audit, new StaticDmAccessOptionsSource(options ?? new DmAccessOptions()), new FakeTimeProvider(new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero)));
    }

    private sealed class FakeDirectory : IDmDirectory
    {
        public Task<DmInfo?> FindAsync(Guid gcId, CancellationToken ct) =>
            Task.FromResult(gcId == _gc ? new DmInfo(_gc, [_alice.Id, _bob.Id]) : null);
    }

    private sealed class FakeEvents : IDmAccessEvents
    {
        public readonly List<string> Kinds = [];

        public Task<long> AppendAsync(Guid gcId, string kind, Guid requestId, Guid requester, Guid actor, CancellationToken ct)
        {
            Kinds.Add(kind);
            return Task.FromResult(100L + Kinds.Count);
        }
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

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Request_records_one_pending_row_one_event_and_one_audit_entry()
    {
        var rig = new Rig();

        var result = await rig.Service.RequestAsync(_carol, _gc, Ct);

        Assert.Equal(DmAccessOutcome.Requested, result.Outcome);
        Assert.Equal(GcAccessStatus.Pending, Assert.Single(rig.Ledger.Rows).Status);
        Assert.Equal(["access_requested"], rig.Events.Kinds);
        Assert.Equal("dm.access.requested", Assert.Single(rig.Audit.Entries).Kind);
    }

    [Fact]
    public async Task A_repeat_request_returns_the_pending_one()
    {
        var rig = new Rig();
        var first = await rig.Service.RequestAsync(_carol, _gc, Ct);

        var second = await rig.Service.RequestAsync(_carol, _gc, Ct);

        Assert.Equal(DmAccessOutcome.AlreadyPending, second.Outcome);
        Assert.Equal(first.Request!.Id, second.Request!.Id);
        Assert.Single(rig.Ledger.Rows);
    }

    [Fact]
    public async Task Members_and_the_owner_need_no_request()
    {
        var rig = new Rig();

        Assert.Equal(DmAccessOutcome.AlreadyAllowed, (await rig.Service.RequestAsync(_alice, _gc, Ct)).Outcome);
        Assert.Equal(DmAccessOutcome.AlreadyAllowed, (await rig.Service.RequestAsync(_owner, _gc, Ct)).Outcome);
        Assert.Empty(rig.Ledger.Rows);
    }

    [Fact]
    public async Task Request_for_an_unknown_gc_is_not_a_dm()
    {
        var rig = new Rig();

        Assert.Equal(DmAccessOutcome.NotADm, (await rig.Service.RequestAsync(_carol, Guid.NewGuid(), Ct)).Outcome);
    }

    [Fact]
    public async Task Owner_grant_opens_the_read_and_is_audited()
    {
        var rig = new Rig();
        var request = (await rig.Service.RequestAsync(_carol, _gc, Ct)).Request!;
        Assert.False((await rig.Service.AuthorizeReadAsync(_carol, _gc, Ct)).Allowed);

        var result = await rig.Service.DecideAsync(_owner, request.Id, approve: true, Ct);

        Assert.Equal(DmAccessOutcome.Granted, result.Outcome);
        var read = await rig.Service.AuthorizeReadAsync(_carol, _gc, Ct);
        Assert.True(read.Allowed);
        Assert.Equal(DmReadBasis.Grant, read.Basis);
        Assert.Contains("access_granted", rig.Events.Kinds);
        Assert.Contains(rig.Audit.Entries, e => e.Kind == "dm.access.granted" && e.Actor == _owner.Id.ToString("D"));
    }

    [Fact]
    public async Task A_grant_records_the_seq_of_its_system_event_and_a_grant_without_one_reads_nothing()
    {
        var rig = new Rig();
        var request = (await rig.Service.RequestAsync(_carol, _gc, Ct)).Request!;

        var result = await rig.Service.DecideAsync(_owner, request.Id, approve: true, Ct);

        Assert.Equal(102L, result.Request!.DecidedSeq);
        Assert.Equal(102L, rig.Ledger.Rows[0].DecidedSeq);

        rig.Ledger.Rows[0] = rig.Ledger.Rows[0] with { DecidedSeq = null };
        Assert.False((await rig.Service.AuthorizeReadAsync(_carol, _gc, Ct)).Allowed);
    }

    [Fact]
    public async Task A_decision_that_died_before_its_seq_is_finished_by_deciding_again()
    {
        var rig = new Rig();
        var request = (await rig.Service.RequestAsync(_carol, _gc, Ct)).Request!;
        await rig.Service.DecideAsync(_owner, request.Id, approve: true, Ct);
        // The earlier call died after the row was resolved, before the seq was stored.
        rig.Ledger.Rows[0] = rig.Ledger.Rows[0] with { DecidedSeq = null };
        Assert.False((await rig.Service.AuthorizeReadAsync(_carol, _gc, Ct)).Allowed);

        var again = await rig.Service.DecideAsync(_owner, request.Id, approve: true, Ct);

        Assert.Equal(DmAccessOutcome.Granted, again.Outcome);
        Assert.NotNull(rig.Ledger.Rows[0].DecidedSeq);
        Assert.True((await rig.Service.AuthorizeReadAsync(_carol, _gc, Ct)).Allowed);
    }

    [Fact]
    public async Task A_stranded_grant_is_not_finished_by_someone_who_may_not_decide_or_by_the_opposite_decision()
    {
        var rig = new Rig();
        var request = (await rig.Service.RequestAsync(_carol, _gc, Ct)).Request!;
        await rig.Service.DecideAsync(_owner, request.Id, approve: true, Ct);
        rig.Ledger.Rows[0] = rig.Ledger.Rows[0] with { DecidedSeq = null };

        Assert.Equal(DmAccessOutcome.NotAllowed, (await rig.Service.DecideAsync(_agent, request.Id, approve: true, Ct)).Outcome);
        Assert.Equal(DmAccessOutcome.NotPending, (await rig.Service.DecideAsync(_owner, request.Id, approve: false, Ct)).Outcome);
        Assert.Null(rig.Ledger.Rows[0].DecidedSeq);
    }

    [Fact]
    public async Task Owner_deny_keeps_the_read_closed()
    {
        var rig = new Rig();
        var request = (await rig.Service.RequestAsync(_carol, _gc, Ct)).Request!;

        var result = await rig.Service.DecideAsync(_owner, request.Id, approve: false, Ct);

        Assert.Equal(DmAccessOutcome.Denied, result.Outcome);
        Assert.False((await rig.Service.AuthorizeReadAsync(_carol, _gc, Ct)).Allowed);
        Assert.Contains(rig.Audit.Entries, e => e.Kind == "dm.access.denied");
    }

    [Fact]
    public async Task An_agent_cannot_decide_even_when_it_is_a_dm_member_and_the_refusal_is_audited()
    {
        var rig = new Rig(new DmAccessOptions(DmApprovers.OwnerOrDmMember));
        var request = (await rig.Service.RequestAsync(_carol, _gc, Ct)).Request!;

        var result = await rig.Service.DecideAsync(_bob, request.Id, approve: true, Ct);

        Assert.Equal(DmAccessOutcome.NotAllowed, result.Outcome);
        Assert.Equal(GcAccessStatus.Pending, rig.Ledger.Rows[0].Status);
        Assert.Contains(rig.Audit.Entries, e => e.Kind == "dm.access.refused");
    }

    [Fact]
    public async Task A_member_decides_only_when_the_setting_allows_it()
    {
        var ownerOnly = new Rig();
        var open = new Rig(new DmAccessOptions(DmApprovers.OwnerOrDmMember));
        var r1 = (await ownerOnly.Service.RequestAsync(_carol, _gc, Ct)).Request!;
        var r2 = (await open.Service.RequestAsync(_carol, _gc, Ct)).Request!;

        Assert.Equal(DmAccessOutcome.NotAllowed, (await ownerOnly.Service.DecideAsync(_alice, r1.Id, true, Ct)).Outcome);
        Assert.Equal(DmAccessOutcome.Granted, (await open.Service.DecideAsync(_alice, r2.Id, true, Ct)).Outcome);
    }

    [Fact]
    public async Task A_resolved_request_cannot_be_decided_again()
    {
        var rig = new Rig();
        var request = (await rig.Service.RequestAsync(_carol, _gc, Ct)).Request!;
        await rig.Service.DecideAsync(_owner, request.Id, true, Ct);

        Assert.Equal(DmAccessOutcome.NotPending, (await rig.Service.DecideAsync(_owner, request.Id, false, Ct)).Outcome);
        Assert.Equal(DmAccessOutcome.NotPending, (await rig.Service.DecideAsync(_owner, Guid.NewGuid(), true, Ct)).Outcome);
    }

    [Fact]
    public async Task Owner_reads_without_a_request_and_each_read_is_audited_with_the_marker()
    {
        var rig = new Rig();

        var read = await rig.Service.AuthorizeReadAsync(_owner, _gc, Ct);

        Assert.True(read.Allowed);
        Assert.Equal(DmReadBasis.Owner, read.Basis);
        Assert.True(read.ShowOwnerReadMarker);
        Assert.Equal("dm.owner_read", Assert.Single(rig.Audit.Entries).Kind);
        await rig.Service.AuthorizeReadAsync(_owner, _gc, Ct);
        Assert.Equal(2, rig.Audit.Entries.Count);
    }

    [Fact]
    public async Task Marker_follows_the_setting()
    {
        var rig = new Rig(new DmAccessOptions(ShowOwnerReadMarker: false));

        Assert.False((await rig.Service.AuthorizeReadAsync(_owner, _gc, Ct)).ShowOwnerReadMarker);
    }

    [Fact]
    public async Task Members_read_without_an_audit_entry_and_outsiders_and_agents_cannot()
    {
        var rig = new Rig();

        var member = await rig.Service.AuthorizeReadAsync(_alice, _gc, Ct);
        var outsider = await rig.Service.AuthorizeReadAsync(_carol, _gc, Ct);
        var agent = await rig.Service.AuthorizeReadAsync(_agent, _gc, Ct);

        Assert.Equal(DmReadBasis.Member, member.Basis);
        Assert.False(outsider.Allowed);
        Assert.False(agent.Allowed);
        Assert.Empty(rig.Audit.Entries);
    }

    [Fact]
    public async Task A_revoked_grant_reads_nothing_is_audited_and_the_requester_may_ask_again()
    {
        var rig = new Rig();
        var request = (await rig.Service.RequestAsync(_carol, _gc, Ct)).Request!;
        await rig.Service.DecideAsync(_owner, request.Id, approve: true, Ct);
        Assert.True((await rig.Service.AuthorizeReadAsync(_carol, _gc, Ct)).Allowed);

        var result = await rig.Service.RevokeAsync(_owner, request.Id, Ct);

        Assert.Equal(DmAccessOutcome.Revoked, result.Outcome);
        Assert.False((await rig.Service.AuthorizeReadAsync(_carol, _gc, Ct)).Allowed);
        Assert.Contains("access_revoked", rig.Events.Kinds);
        Assert.Contains(rig.Audit.Entries, e => e.Kind == "dm.access.revoked" && e.Actor == _owner.Id.ToString("D"));
        Assert.Equal(DmAccessOutcome.Requested, (await rig.Service.RequestAsync(_carol, _gc, Ct)).Outcome);
    }

    [Fact]
    public async Task Only_an_approved_request_can_be_revoked_and_only_by_someone_who_may_decide()
    {
        var rig = new Rig();
        var request = (await rig.Service.RequestAsync(_carol, _gc, Ct)).Request!;

        Assert.Equal(DmAccessOutcome.NotPending, (await rig.Service.RevokeAsync(_owner, request.Id, Ct)).Outcome);
        await rig.Service.DecideAsync(_owner, request.Id, approve: true, Ct);

        Assert.Equal(DmAccessOutcome.NotAllowed, (await rig.Service.RevokeAsync(_alice, request.Id, Ct)).Outcome);
        Assert.Equal(DmAccessOutcome.NotAllowed, (await rig.Service.RevokeAsync(_carol, request.Id, Ct)).Outcome);
        Assert.Equal(DmAccessOutcome.NotAllowed, (await rig.Service.RevokeAsync(_bob, request.Id, Ct)).Outcome);
        Assert.True((await rig.Service.AuthorizeReadAsync(_carol, _gc, Ct)).Allowed);
        Assert.Equal(DmAccessOutcome.NotPending, (await rig.Service.RevokeAsync(_owner, Guid.NewGuid(), Ct)).Outcome);
    }

    [Fact]
    public async Task A_requester_cannot_approve_their_own_request_even_when_members_may_decide()
    {
        var rig = new Rig(new DmAccessOptions(DmApprovers.OwnerOrDmMember));
        var request = (await rig.Service.RequestAsync(_carol, _gc, Ct)).Request!;

        var result = await rig.Service.DecideAsync(_carol, request.Id, approve: true, Ct);

        Assert.Equal(DmAccessOutcome.NotAllowed, result.Outcome);
        Assert.False((await rig.Service.AuthorizeReadAsync(_carol, _gc, Ct)).Allowed);
        Assert.Contains(rig.Audit.Entries, e => e.Kind == "dm.access.refused");
    }

    [Fact]
    public async Task The_pending_list_is_for_deciders_only()
    {
        var rig = new Rig();
        await rig.Service.RequestAsync(_carol, _gc, Ct);

        var asOwner = await rig.Service.ListPendingAsync(_owner, _gc, Ct);
        Assert.Equal(DmAccessOutcome.Requested, asOwner.Outcome);
        Assert.Single(asOwner.Requests);
        Assert.Equal(DmAccessOutcome.NotAllowed, (await rig.Service.ListPendingAsync(_alice, _gc, Ct)).Outcome);
        Assert.Equal(DmAccessOutcome.NotAllowed, (await rig.Service.ListPendingAsync(_carol, _gc, Ct)).Outcome);
        Assert.Equal(DmAccessOutcome.NotADm, (await rig.Service.ListPendingAsync(_owner, Guid.NewGuid(), Ct)).Outcome);
    }

    [Fact]
    public async Task An_agent_may_request_access()
    {
        var rig = new Rig();

        Assert.Equal(DmAccessOutcome.Requested, (await rig.Service.RequestAsync(_agent, _gc, Ct)).Outcome);
    }
}
