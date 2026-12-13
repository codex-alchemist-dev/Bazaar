using System.Security.Cryptography;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Policy;
using static Bazaar.Server.Security.Tests.Approvals.ApprovalTestData;
using DecisionOutcome = Bazaar.Server.Security.Approvals.ApprovalService.DecisionOutcome;

namespace Bazaar.Server.Security.Tests.Approvals;

/// <summary>Revoke of an approved, unused grant, the note and chat link, and the notifier calls (doc 15, "Chat lines, note and revoke", PROPOSED).</summary>
public sealed class ApprovalRevokeTests : IDisposable
{
    private sealed class Notices : IApprovalNotifier
    {
        public readonly List<(Guid Id, ApprovalOutcomeKind Kind)> Decided = [];
        public readonly List<Guid> Filed = [];
        public bool Throw;

        public ValueTask FiledAsync(ApprovalRequest request, Guid? turnId, CancellationToken ct = default)
        {
            Filed.Add(request.Id);
            return Throw ? throw new InvalidOperationException("chat down") : ValueTask.CompletedTask;
        }

        public ValueTask DecidedAsync(ApprovalRequest request, ApprovalOutcomeKind outcome, CancellationToken ct = default)
        {
            Decided.Add((request.Id, outcome));
            return Throw ? throw new InvalidOperationException("chat down") : ValueTask.CompletedTask;
        }
    }

    private readonly ECDsa _key = Signing.NewKey();
    private readonly InMemoryApprovalStore _store = new();
    private readonly Notices _notices = new();
    private readonly ApprovalService _service;
    private readonly ApprovalServiceToolGrantBroker _broker;

    public ApprovalRevokeTests()
    {
        _service = new ApprovalService(_store, Signing.RegistryWith(_key), new InMemoryRateBucketStore(), new ApprovalOptions(), _notices);
        _broker = new ApprovalServiceToolGrantBroker(_service, _store, _notices);
    }

    public void Dispose() => _key.Dispose();

    private async Task<ApprovalRequest> ApprovedAsync()
    {
        var request = Present((await _service.RequestAsync(Context(), Guid.NewGuid(), "OwnerApprovalRequired\nnote", Ct)).Request);
        var signature = Signing.Sign(_key, request.Id, ApprovalDecision.Approve, request.ArgsHash, request.ExpiresAt);
        Assert.Equal(DecisionOutcome.Recorded, (await _service.DecideAsync(request.Id, ApprovalDecision.Approve, Signing.DeviceId, signature, Now.AddMinutes(1), Ct)).Outcome);
        return request;
    }

    private Task<ApprovalService.DecisionResult> RevokeAsync(ApprovalRequest request, ApprovalDecision signed = ApprovalDecision.Deny) =>
        _service.RevokeAsync(request.Id, Signing.DeviceId, Signing.Sign(_key, request.Id, signed, request.ArgsHash, request.ExpiresAt), Now.AddMinutes(2), Ct);

    [Fact]
    public async Task The_request_keeps_the_chat_and_a_clean_note()
    {
        var request = await ApprovedAsync();
        var stored = Present(await _store.GetAsync(request.Id, Ct));
        Assert.NotNull(stored.GcId);
        Assert.Equal("OwnerApprovalRequired note", stored.Note);
    }

    [Fact]
    public async Task A_signed_revoke_ends_an_approved_grant_and_says_so_once()
    {
        var request = await ApprovedAsync();
        var result = await RevokeAsync(request);

        Assert.Equal(DecisionOutcome.Recorded, result.Outcome);
        Assert.Equal(ApprovalStatus.Revoked, Present(await _store.GetAsync(request.Id, Ct)).Status);
        Assert.Null(await _service.VerifyGrantAsync(request.Id, Context(now: Now.AddMinutes(3)), Ct));
        Assert.Null(await _broker.FindGrantAsync(Context(now: Now.AddMinutes(3)), Ct));
        Assert.Equal(DecisionOutcome.AlreadyDecided, (await RevokeAsync(request)).Outcome);
        Assert.Equal([(request.Id, ApprovalOutcomeKind.Approved), (request.Id, ApprovalOutcomeKind.Revoked)], _notices.Decided);
    }

    [Fact]
    public async Task A_revoke_signed_as_an_approval_is_refused()
    {
        var request = await ApprovedAsync();
        Assert.Equal(DecisionOutcome.InvalidSignature, (await RevokeAsync(request, ApprovalDecision.Approve)).Outcome);
        Assert.Equal(ApprovalStatus.Approved, Present(await _store.GetAsync(request.Id, Ct)).Status);
    }

    [Fact]
    public async Task Only_an_approved_row_can_be_revoked()
    {
        var pending = Present((await _service.RequestAsync(Context(), Ct)).Request);
        Assert.Equal(DecisionOutcome.Conflict, (await RevokeAsync(pending)).Outcome);

        var used = await ApprovedAsync();
        Assert.True(await _service.ConsumeAsync(used.Id, Now.AddMinutes(1), Ct));
        Assert.Equal(DecisionOutcome.Conflict, (await RevokeAsync(used)).Outcome);
        Assert.Equal(DecisionOutcome.NotFound, (await _service.RevokeAsync(Guid.NewGuid(), Signing.DeviceId, new byte[64], Now, Ct)).Outcome);
    }

    [Fact]
    public async Task A_new_request_through_the_broker_says_so_and_a_reused_one_stays_silent_and_a_failing_chat_changes_nothing()
    {
        _notices.Throw = true;
        var filing = new ApprovalFiling(Guid.NewGuid(), Guid.NewGuid(), "why");
        var first = await _broker.FileAsync(Context(), filing, Ct);
        var again = await _broker.FileAsync(Context(), filing, Ct);

        Assert.NotNull(first);
        Assert.Equal(first, again);
        Assert.Equal([first!.Value], _notices.Filed);
        Assert.Equal("why", Present(await _store.GetAsync(first.Value, Ct)).Note);
    }
}
