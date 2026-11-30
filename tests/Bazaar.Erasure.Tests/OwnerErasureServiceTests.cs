using Bazaar.Approvals;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Erasure.Abstractions;
using Bazaar.Server.Wire.Connection;
using Bazaar.Server.Wire.Sync;

namespace Bazaar.Erasure.Tests;

/// <summary>Docs 01 and 15: erasure is triggered only through the owner-approved path. A refusal destroys nothing.</summary>
public sealed class OwnerErasureServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid _owner = Guid.NewGuid();
    private static readonly Guid _person = Guid.NewGuid();
    private static readonly JsonWireCodec _codec = new();

    private sealed class CountingKeys : IPersonKeyEraser
    {
        public int Calls { get; private set; }

        public Task<PersonKeyEraseResult> EraseAsync(Guid personId, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new PersonKeyEraseResult(1, 0));
        }
    }

    private sealed class NoHold : ILegalHoldReader
    {
        public Task<bool> IsPersonHeldAsync(Guid personId, CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class FakeVerifier(OwnerSignatureVerdict verdict) : IOwnerSignatureVerifier
    {
        public OwnerPayload? Seen { get; private set; }

        public Task<OwnerSignatureVerdict> VerifyAsync(OwnerPayload payload, byte[] signature, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Seen = payload;
            return Task.FromResult(verdict);
        }
    }

    private static (OwnerErasureService Service, CountingKeys Keys, FakeVerifier Verifier) Make(OwnerSignatureVerdict verdict = OwnerSignatureVerdict.Valid)
    {
        var keys = new CountingKeys();
        var verifier = new FakeVerifier(verdict);
        var coordinator = new ErasureCoordinator(keys, new NoHold(), []);
        return (new OwnerErasureService(coordinator, verifier, TimeProvider.System), keys, verifier);
    }

    private static OwnerErasureApproval Approval(string action = ErasureArgs.EraseAction, Guid? person = null, Guid? human = null)
    {
        var now = DateTimeOffset.UtcNow;
        return new OwnerErasureApproval(
            new OwnerPayload(action, Guid.NewGuid(), ErasureArgs.EraseHash(person ?? _person), null, human ?? _owner, "device-1", now, now.AddMinutes(5), new byte[16]),
            [1, 2, 3]);
    }

    [Fact]
    public async Task A_signed_approval_for_this_person_runs_the_erasure()
    {
        var (service, keys, _) = Make();

        var outcome = await service.EraseAsync(_owner, _person, Approval(), Ct);

        Assert.Null(outcome.Refusal);
        Assert.True(outcome.Report!.KeyDestroyed);
        Assert.Equal(1, keys.Calls);
    }

    [Fact]
    public async Task No_approval_destroys_nothing()
    {
        var (service, keys, verifier) = Make();

        var outcome = await service.EraseAsync(_owner, _person, null, Ct);

        Assert.Equal(ErasureRefusal.NotApproved, outcome.Refusal);
        Assert.Equal(0, keys.Calls);
        Assert.Null(verifier.Seen);
    }

    [Fact]
    public async Task An_approval_for_another_person_destroys_nothing()
    {
        var (service, keys, _) = Make();

        var outcome = await service.EraseAsync(_owner, _person, Approval(person: Guid.NewGuid()), Ct);

        Assert.Equal(ErasureRefusal.NotApproved, outcome.Refusal);
        Assert.Equal(0, keys.Calls);
    }

    [Fact]
    public async Task An_approval_for_another_action_or_signer_destroys_nothing()
    {
        var (service, keys, _) = Make();

        Assert.Equal(ErasureRefusal.NotApproved, (await service.EraseAsync(_owner, _person, Approval(action: "legal_hold.release"), Ct)).Refusal);
        Assert.Equal(ErasureRefusal.NotApproved, (await service.EraseAsync(_owner, _person, Approval(human: Guid.NewGuid()), Ct)).Refusal);
        Assert.Equal(0, keys.Calls);
    }

    [Fact]
    public async Task A_refused_signature_destroys_nothing()
    {
        var (service, keys, _) = Make(OwnerSignatureVerdict.BadSignature);

        var outcome = await service.EraseAsync(_owner, _person, Approval(), Ct);

        Assert.Equal(ErasureRefusal.SignatureRefused, outcome.Refusal);
        Assert.Equal(0, keys.Calls);
    }

    [Fact]
    public async Task The_wire_handler_refuses_a_caller_who_is_not_the_owner()
    {
        var (service, keys, _) = Make();
        var handler = new ErasureEraseHandler(service);

        var reply = await handler.HandleAsync(Context(new PrincipalRef(_owner, "human")), Ct);

        Assert.False(reply.IsOk);
        Assert.Equal(WireErrorCodes.Unauthorized, reply.Error!.Code);
        Assert.Equal(0, keys.Calls);
    }

    [Fact]
    public async Task The_wire_handler_builds_the_signed_payload_from_the_authenticated_owner_and_the_person()
    {
        var (service, keys, verifier) = Make();
        var handler = new ErasureEraseHandler(service);

        var reply = await handler.HandleAsync(Context(new PrincipalRef(_owner, "owner")), Ct);

        Assert.True(reply.IsOk);
        var body = _codec.DecodePayload<ErasureEraseReply>(new Envelope(1, "reply", EnvelopeKind.Response, null, null, null, null, null, reply.Payload));
        Assert.Equal(ErasureStatuses.Done, body.Status);
        Assert.Equal(_owner, verifier.Seen!.HumanId);
        Assert.Equal(ErasureArgs.EraseAction, verifier.Seen.Action);
        Assert.True(verifier.Seen.ArgsHash.AsSpan().SequenceEqual(ErasureArgs.EraseHash(_person)));
        Assert.Equal(1, keys.Calls);
    }

    [Fact]
    public async Task The_wire_handler_answers_a_refused_signature_with_status_refused_and_destroys_nothing()
    {
        var (service, keys, _) = Make(OwnerSignatureVerdict.BadSignature);

        var reply = await new ErasureEraseHandler(service).HandleAsync(Context(new PrincipalRef(_owner, "owner")), Ct);

        var body = _codec.DecodePayload<ErasureEraseReply>(new Envelope(1, "reply", EnvelopeKind.Response, null, null, null, null, null, reply.Payload));
        Assert.Equal(ErasureStatuses.Refused, body.Status);
        Assert.Equal(0, keys.Calls);
    }

    private static WireRequestContext Context(PrincipalRef principal)
    {
        var now = DateTimeOffset.UtcNow;
        var request = new ErasureEraseRequest(_person, Guid.NewGuid(), "device-1", now, now.AddMinutes(5), new byte[16], [1, 2, 3]);
        return new WireRequestContext(
            new FakeConnection(principal),
            new Envelope(1, WireTypes.ErasureErase, EnvelopeKind.Request, "r1", null, null, null, null, _codec.EncodePayload(request)));
    }

    private sealed class FakeConnection(PrincipalRef principal) : IWireConnection
    {
        public Guid ConnectionId { get; } = Guid.NewGuid();

        public PrincipalRef Principal => principal;

        public string DeviceId => "device-1";

        public string DeviceClass => "test";

        public IWireCodec Codec => _codec;

        public IReadOnlyList<StreamCursor> HelloCursors => [];

        public ISubscriptionSession? Subscriptions => null;

        public CancellationToken Closed => CancellationToken.None;

        public bool TryEnqueueEvent(Envelope envelope) => true;

        public bool TryEnqueueLagged(Lagged lagged) => true;

        public ValueTask CloseAsync(int closeCode, string reason) => ValueTask.CompletedTask;
    }
}
