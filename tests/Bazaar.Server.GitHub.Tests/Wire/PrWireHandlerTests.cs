using System.Net;
using System.Security.Cryptography;
using Bazaar.Approvals;
using Bazaar.Contracts.GitHub;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Git.GitHub;
using Bazaar.Server.GitHub.Adapter;
using Bazaar.Server.GitHub.Tests.Support;
using Bazaar.Server.GitHub.Wire;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.Server.GitHub.Tests.Wire;

/// <summary>The client PR wire handlers (doc 21) over fake adapter, read model and merge executor, with the real owner verifier.</summary>
public sealed class PrWireHandlerTests
{
    private const string _prId = "PR_kwDO42";
    private const string _head = "a1b2c3d4e5f60718293a4b5c6d7e8f9012345678";
    private const string _moved = "ffffffffffffffffffffffffffffffffffffffff";
    private const string _ownerDeviceId = "device-1";

    private static readonly Guid _ownerHuman = Guid.Parse("0196a6f0-0000-7000-8000-000000000601");
    private static readonly PrRef _pr = new(77, "codex-alchemist-dev", "bazaar", 42);
    private static readonly JsonWireCodec _codec = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string _patch = "@@ -1,2 +1,3 @@\n a\n-b\n+c\n+d\n@@ -10 +11 @@\n-x\n+y";

    // ---- doubles ----

    private sealed class FakeConnection(string kind) : IWireConnection
    {
        public Guid ConnectionId { get; } = Guid.CreateVersion7();
        public PrincipalRef Principal { get; } = new(Guid.CreateVersion7(), kind);
        public string DeviceId => "test";
        public string DeviceClass => "test";
        public IWireCodec Codec => _codec;
        public IReadOnlyList<StreamCursor> HelloCursors => [];
        public Bazaar.Server.Wire.Sync.ISubscriptionSession? Subscriptions => null;
        public CancellationToken Closed => CancellationToken.None;
        public bool TryEnqueueEvent(Envelope envelope) => true;
        public bool TryEnqueueLagged(Lagged lagged) => true;
        public ValueTask CloseAsync(int closeCode, string reason) => ValueTask.CompletedTask;
    }

    private sealed class FakeAdapter : IGitHubAdapter
    {
        public string Head { get; set; } = _head;
        public List<ReviewRequest> Reviews { get; } = [];
        public int FileCalls { get; private set; }

        public Task<PullRequestRef> OpenDraftPrAsync(OpenPrRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PrFile>> GetPrFilesAsync(PrRef pr, string headSha, CancellationToken cancellationToken)
        {
            FileCalls++;
            return Task.FromResult<IReadOnlyList<PrFile>>([new PrFile("src/a.cs", "modified", 3, 2, _patch)]);
        }

        public Task PostReviewAsync(PrRef pr, ReviewRequest review, CancellationToken cancellationToken)
        {
            Reviews.Add(review);
            return Task.CompletedTask;
        }

        public Task<string> GetHeadShaAsync(PrRef pr, CancellationToken cancellationToken) => Task.FromResult(Head);

        public Func<PrChecksRollup> ChecksSource { get; set; } = () => PrChecksRollup.Passing;

        public Task<PrChecksState> GetChecksStateAsync(PrRef pr, string headSha, CancellationToken cancellationToken) =>
            Task.FromResult(ChecksSource() switch
            {
                PrChecksRollup.Passing => PrChecksState.Passing,
                PrChecksRollup.Failing => PrChecksState.Failing,
                PrChecksRollup.Pending => PrChecksState.Pending,
                _ => PrChecksState.NoChecks,
            });
    }

    private sealed class FakeReads : IGitHubPrReadModel
    {
        public PrChecksRollup Checks { get; set; } = PrChecksRollup.Passing;

        public Task<PrRef?> ResolveAsync(string prId, CancellationToken cancellationToken) =>
            Task.FromResult<PrRef?>(prId == _prId ? _pr : null);

        public Task<PrListReply> ListAsync(PrListRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new PrListReply(
                [new PrListRow(_prId, "codex-alchemist-dev/bazaar", 42, "Add x", "bot", PrAuthorKind.Agent, false, _head, Checks, 5)], null));

        public Task<PrSummaryReply?> GetSummaryAsync(string prId, PrRef pr, CancellationToken cancellationToken) =>
            Task.FromResult<PrSummaryReply?>(new PrSummaryReply(prId, _head, "text", [new PrChangedFile("src/a.cs", "modified", 3, 2)], Checks, true, null));

        public Task<PrChecksRollup> GetChecksAsync(PrRef pr, string headSha, CancellationToken cancellationToken) => Task.FromResult(Checks);
    }

    private static WireRequestContext Request<T>(IWireConnection connection, string type, T payload) =>
        new(connection, new Envelope(1, type, EnvelopeKind.Request, "req-1", null, null, null, null, _codec.EncodePayload(payload)));

    private static T Decode<T>(WireReply reply)
    {
        Assert.True(reply.IsOk, reply.Error?.Message);
        var envelope = new Envelope(1, "reply", EnvelopeKind.Response, "req-1", null, null, null, null, reply.Payload);
        return _codec.DecodePayload<T>(envelope);
    }

    // ---- read side ----

    [Fact]
    public async Task List_and_summary_answer_the_owner_from_the_read_model()
    {
        var reads = new FakeReads();
        var owner = new FakeConnection("owner");

        var list = Decode<PrListReply>(await new PrListWireHandler(reads).HandleAsync(
            Request(owner, WireTypes.PrList, new PrListRequest(null, PrListState.Open, null, null)), Ct));
        var summary = Decode<PrSummaryReply>(await new PrSummaryWireHandler(reads).HandleAsync(
            Request(owner, WireTypes.PrSummary, new PrSummaryRequest(_prId)), Ct));

        Assert.Equal(_prId, Assert.Single(list.Rows).PrId);
        Assert.Equal(_head, summary.HeadSha);
        Assert.True(summary.ReviewerApproved);
    }

    [Fact]
    public async Task An_unknown_pr_summary_and_a_non_owner_are_both_not_found()
    {
        var reads = new FakeReads();
        var handler = new PrSummaryWireHandler(reads);

        var unknown = await handler.HandleAsync(Request(new FakeConnection("owner"), WireTypes.PrSummary, new PrSummaryRequest("nope")), Ct);
        var agent = await handler.HandleAsync(Request(new FakeConnection("agent"), WireTypes.PrSummary, new PrSummaryRequest(_prId)), Ct);

        Assert.Equal(WireErrorCodes.NotFound, unknown.Error!.Code);
        Assert.Equal(WireErrorCodes.NotFound, agent.Error!.Code);
    }

    [Fact]
    public async Task Hunks_at_the_current_head_are_parsed_and_keyed_by_it()
    {
        var forge = new FakeForge();
        var handler = new PrHunksWireHandler(forge, new FakeReads());

        var reply = Decode<PrHunksReply>(await handler.HandleAsync(
            Request(new FakeConnection("owner"), WireTypes.PrHunks, new PrHunksRequest(_prId, _head, "src/a.cs", null)), Ct));

        Assert.Equal(PrHunksStatus.Ok, reply.Status);
        Assert.Equal(new Bazaar.Server.Git.PrRef("github", "codex-alchemist-dev/bazaar", 42), forge.PrsSeen[0]);
        Assert.All(forge.InstallationsSeen, installation => Assert.Equal(77L, installation));
        Assert.Equal(_head, reply.HeadSha);
        Assert.Equal(2, reply.Hunks.Count);
        Assert.Equal((1, 2, 1, 3), (reply.Hunks[0].OldStart, reply.Hunks[0].OldCount, reply.Hunks[0].NewStart, reply.Hunks[0].NewCount));
        Assert.Equal((10, 1, 11, 1), (reply.Hunks[1].OldStart, reply.Hunks[1].OldCount, reply.Hunks[1].NewStart, reply.Hunks[1].NewCount));
        Assert.Equal([" a", "-b", "+c", "+d"], reply.Hunks[0].Lines);
    }

    [Fact]
    public async Task Hunks_for_a_stale_head_reply_stale_with_the_current_sha_and_no_hunks()
    {
        var forge = new FakeForge { Head = _moved };
        var handler = new PrHunksWireHandler(forge, new FakeReads());

        var reply = Decode<PrHunksReply>(await handler.HandleAsync(
            Request(new FakeConnection("owner"), WireTypes.PrHunks, new PrHunksRequest(_prId, _head, "src/a.cs", null)), Ct));

        Assert.Equal(PrHunksStatus.Stale, reply.Status);
        Assert.Equal(_moved, reply.HeadSha);
        Assert.Empty(reply.Hunks);
        Assert.Equal(0, forge.FileCalls);
    }

    [Fact]
    public async Task Hunks_stale_from_the_provider_race_also_reply_stale()
    {
        var forge = new FakeForge { MovedDuringFiles = _moved };
        var handler = new PrHunksWireHandler(forge, new FakeReads());

        var reply = Decode<PrHunksReply>(await handler.HandleAsync(
            Request(new FakeConnection("owner"), WireTypes.PrHunks, new PrHunksRequest(_prId, _head, "src/a.cs", null)), Ct));

        Assert.Equal(PrHunksStatus.Stale, reply.Status);
        Assert.Equal(_moved, reply.HeadSha);
        Assert.Empty(reply.Hunks);
    }

    // ---- review ----

    [Theory]
    [InlineData("approve")]
    [InlineData("APPROVE")]
    [InlineData("")]
    public async Task Review_refuses_approve_and_posts_nothing(string reviewEvent)
    {
        var forge = new FakeForge();
        var handler = new PrReviewWireHandler(forge, new FakeReads());

        var reply = Decode<PrReviewReply>(await handler.HandleAsync(
            Request(new FakeConnection("owner"), WireTypes.PrReview, new PrReviewRequest(_prId, _head, reviewEvent, "lgtm")), Ct));

        Assert.Equal(PrReviewStatus.Refused, reply.Status);
        Assert.Empty(forge.Reviews);
    }

    [Theory]
    [InlineData(PrReviewEvents.Comment, Bazaar.Server.Git.ReviewEvent.Comment)]
    [InlineData(PrReviewEvents.RequestChanges, Bazaar.Server.Git.ReviewEvent.RequestChanges)]
    public async Task Review_applies_comment_and_request_changes_at_the_current_head(string reviewEvent, Bazaar.Server.Git.ReviewEvent githubEvent)
    {
        var forge = new FakeForge();
        var handler = new PrReviewWireHandler(forge, new FakeReads());

        var reply = Decode<PrReviewReply>(await handler.HandleAsync(
            Request(new FakeConnection("owner"), WireTypes.PrReview, new PrReviewRequest(_prId, _head, reviewEvent, "note")), Ct));

        Assert.Equal(PrReviewStatus.Applied, reply.Status);
        var posted = Assert.Single(forge.Reviews);
        Assert.Equal(githubEvent, posted.Review.Event);
        Assert.Equal(_head, posted.Review.HeadSha);
        Assert.Equal(new Bazaar.Server.Git.PrRef("github", "codex-alchemist-dev/bazaar", 42), posted.Pr);
        Assert.All(forge.InstallationsSeen, installation => Assert.Equal(77L, installation));
    }

    [Fact]
    public async Task Review_at_a_stale_head_replies_stale_and_posts_nothing()
    {
        var forge = new FakeForge { Head = _moved };
        var handler = new PrReviewWireHandler(forge, new FakeReads());

        var reply = Decode<PrReviewReply>(await handler.HandleAsync(
            Request(new FakeConnection("owner"), WireTypes.PrReview, new PrReviewRequest(_prId, _head, PrReviewEvents.Comment, "note")), Ct));

        Assert.Equal(PrReviewStatus.Stale, reply.Status);
        Assert.Equal(_moved, reply.HeadSha);
        Assert.Empty(forge.Reviews);
    }

    // ---- merge ----

    [Fact]
    public void Handlers_serve_the_documented_message_types()
    {
        var reads = new FakeReads();
        var adapter = new FakeForge();
        Assert.Equal("pr.list", new PrListWireHandler(reads).Type);
        Assert.Equal("pr.summary", new PrSummaryWireHandler(reads).Type);
        Assert.Equal("pr.hunks", new PrHunksWireHandler(adapter, reads).Type);
        Assert.Equal("pr.review", new PrReviewWireHandler(adapter, reads).Type);
    }
}
