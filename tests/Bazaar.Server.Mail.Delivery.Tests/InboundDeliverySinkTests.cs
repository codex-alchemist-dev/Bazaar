using System.Collections.Immutable;
using Bazaar.Server.Mail.BuiltIn;
using Bazaar.Server.Mail.Inbound;
using Bazaar.Server.Mail.Quarantine;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Mail.Delivery.Tests;

/// <summary>The inbound sink (doc 22 inbound flow, WP4): what is stored, what is held, what the inbox GC is told, and what the sender hears.</summary>
public class InboundDeliverySinkTests
{
    private static readonly MailInboxRoute _route = new(Guid.NewGuid(), Guid.NewGuid());

    private static InboundDeliverySink Build(
        FakePipeline pipeline,
        FakeStore store,
        MailInboxRoute? route = null,
        FakeTriage? triage = null,
        FakePoster? poster = null) =>
        new(pipeline, store, route is null ? null : new FakeRouter(route), triage, poster, NullLogger<InboundDeliverySink>.Instance);

    private static FakePipeline Clean() => new(_ => Samples.Delivered());

    [Fact]
    public async Task Clean_mail_with_an_accepted_hand_over_is_stored_then_delivered_and_announced()
    {
        var store = new FakeStore();
        var triage = new FakeTriage(FakeTriage.Accepted);
        var poster = new FakePoster();

        var result = await Build(Clean(), store, _route, triage, poster).DeliverAsync(Samples.Raw(), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.Accepted, result.Outcome);
        var stored = Assert.Single(store.Stored);
        Assert.Equal(StoredMailState.Held, stored.State);
        var id = Assert.Single(store.States).Key;
        Assert.Equal(StoredMailState.Delivered, store.States[id].State);
        Assert.NotNull(store.States[id].Gc);
        Assert.Equal((_route.AgentId, id), Assert.Single(triage.Calls));
        var notice = Assert.Single(poster.Posted);
        Assert.Equal(id, notice.MailMessageId);
        Assert.Equal("sender.example", notice.SenderDomain);
        Assert.Equal(["spf=pass", "dkim=fail", "dmarc=pass"], notice.ScreenCodes);
        Assert.Equal(_route.InboxGcId, notice.Route.InboxGcId);
    }

    [Fact]
    public async Task The_stored_row_carries_the_raw_bytes_the_screen_codes_and_the_dedupe_key()
    {
        var store = new FakeStore();
        var raw = Samples.Raw();

        await Build(Clean(), store).DeliverAsync(raw, TestContext.Current.CancellationToken);

        var stored = Assert.Single(store.Stored);
        Assert.Equal(raw.Bytes.ToArray(), stored.Raw.ToArray());
        Assert.Equal("<m1@example.test>", stored.RfcMessageId);
        Assert.Equal(raw.ReceivedAt, stored.ReceivedAt);
        Assert.Contains("\"spf\":\"pass\"", stored.AuthenticationJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Quarantined_and_dropped_mail_answers_accepted_and_stores_nothing()
    {
        foreach (var disposition in new[] { InboundDisposition.Quarantined, InboundDisposition.Dropped })
        {
            var store = new FakeStore();
            var pipeline = new FakePipeline(_ => new InboundResult(
                disposition, new QuarantineDecision(QuarantineAction.Quarantine, [QuarantineReason.ScamSuspected]), Guid.NewGuid(), null));
            var poster = new FakePoster();

            var result = await Build(pipeline, store, _route, new FakeTriage(FakeTriage.Accepted), poster).DeliverAsync(Samples.Raw(), TestContext.Current.CancellationToken);

            Assert.Equal(MailHandOverOutcome.Accepted, result.Outcome);
            Assert.Empty(store.Stored);
            Assert.Empty(poster.Posted);
        }
    }

    [Fact]
    public async Task A_reader_that_fails_leaves_the_mail_held_and_posts_nothing_and_the_sender_still_hears_accepted()
    {
        var store = new FakeStore();
        var poster = new FakePoster();
        var triage = new FakeTriage(() => throw new InvalidOperationException("reader down"));

        var result = await Build(Clean(), store, _route, triage, poster).DeliverAsync(Samples.Raw(), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.Accepted, result.Outcome);
        Assert.Equal(StoredMailState.Held, Assert.Single(store.States).Value.State);
        Assert.Empty(poster.Posted);
    }

    [Fact]
    public async Task A_hand_over_the_validator_rejects_leaves_the_mail_held()
    {
        var store = new FakeStore();
        var poster = new FakePoster();

        await Build(Clean(), store, _route, new FakeTriage(FakeTriage.Quarantined), poster).DeliverAsync(Samples.Raw(), TestContext.Current.CancellationToken);

        Assert.Equal(StoredMailState.Held, Assert.Single(store.States).Value.State);
        Assert.Empty(poster.Posted);
    }

    [Fact]
    public async Task A_failed_intake_leaves_the_mail_held()
    {
        var store = new FakeStore();
        var poster = new FakePoster();
        var triage = new FakeTriage(() => new Bazaar.Server.ReaderSessions.HandoverIntakeResult.Failed("model down"));

        await Build(Clean(), store, _route, triage, poster).DeliverAsync(Samples.Raw(), TestContext.Current.CancellationToken);

        Assert.Equal(StoredMailState.Held, Assert.Single(store.States).Value.State);
        Assert.Empty(poster.Posted);
    }

    [Fact]
    public async Task A_gc_that_cannot_take_the_post_leaves_the_mail_held()
    {
        var store = new FakeStore();

        var result = await Build(Clean(), store, _route, new FakeTriage(FakeTriage.Accepted), new FakePoster(fail: true))
            .DeliverAsync(Samples.Raw(), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.Accepted, result.Outcome);
        Assert.Equal(StoredMailState.Held, Assert.Single(store.States).Value.State);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    public async Task Without_the_whole_reader_route_the_mail_is_stored_only_as_received(bool route, bool triage, bool poster)
    {
        var store = new FakeStore();
        var posted = new FakePoster();
        var sink = Build(
            Clean(), store, route ? _route : null, triage ? new FakeTriage(FakeTriage.Accepted) : null, poster ? posted : null);

        var result = await sink.DeliverAsync(Samples.Raw(), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.Accepted, result.Outcome);
        Assert.Equal(StoredMailState.Received, Assert.Single(store.Stored).State);
        Assert.Empty(posted.Posted);
    }

    [Fact]
    public async Task A_failure_to_store_answers_try_later()
    {
        var store = new FakeStore { FailOnStore = true };

        var result = await Build(Clean(), store).DeliverAsync(Samples.Raw(), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.TemporaryFailure, result.Outcome);
    }

    [Fact]
    public async Task A_failing_pipeline_answers_try_later_and_stores_nothing()
    {
        var store = new FakeStore();
        var pipeline = new FakePipeline(_ => throw new InvalidOperationException("quarantine store down"));

        var result = await Build(pipeline, store).DeliverAsync(Samples.Raw(), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.TemporaryFailure, result.Outcome);
        Assert.Empty(store.Stored);
    }

    [Fact]
    public async Task A_repeat_of_the_same_message_id_stores_once_and_runs_the_reader_once()
    {
        var store = new FakeStore();
        var triage = new FakeTriage(FakeTriage.Accepted);
        var poster = new FakePoster();
        var sink = Build(Clean(), store, _route, triage, poster);

        var first = await sink.DeliverAsync(Samples.Raw(), TestContext.Current.CancellationToken);
        var second = await sink.DeliverAsync(Samples.Raw(), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.Accepted, first.Outcome);
        Assert.Equal(MailHandOverOutcome.Accepted, second.Outcome);
        Assert.Single(store.Stored);
        Assert.Single(triage.Calls);
        Assert.Single(poster.Posted);
    }

    [Fact]
    public async Task A_message_without_a_message_id_is_keyed_by_a_digest_of_its_bytes()
    {
        var store = new FakeStore();
        var pipeline = new FakePipeline(_ => Samples.Delivered(Samples.Parsed(messageId: null)));
        var sink = Build(pipeline, store);

        await sink.DeliverAsync(Samples.Raw("Subject: a\r\n\r\none"), TestContext.Current.CancellationToken);
        await sink.DeliverAsync(Samples.Raw("Subject: a\r\n\r\none"), TestContext.Current.CancellationToken);
        await sink.DeliverAsync(Samples.Raw("Subject: a\r\n\r\ntwo"), TestContext.Current.CancellationToken);

        Assert.Equal(2, store.Stored.Count);
        Assert.All(store.Stored, s => Assert.StartsWith("sha256:", s.RfcMessageId, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_mailbox_that_no_longer_exists_is_refused()
    {
        var store = new FakeStore { Mailbox = null };

        var result = await Build(Clean(), store).DeliverAsync(Samples.Raw(), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.Rejected, result.Outcome);
    }

    [Fact]
    public async Task The_inbox_notice_never_carries_the_body_the_subject_or_a_link()
    {
        var writer = new FakeLogWriter();
        var store = new FakeStore();
        var sink = new InboundDeliverySink(
            Clean(), store, new FakeRouter(_route), new FakeTriage(FakeTriage.Accepted), new GcInboxMailPoster(writer), NullLogger<InboundDeliverySink>.Instance);

        await sink.DeliverAsync(Samples.Raw(), TestContext.Current.CancellationToken);

        var request = Assert.Single(writer.Requests);
        Assert.Equal("external_mail", request.Kind);
        Assert.Equal(Bazaar.Contracts.Gc.SourceTrust.External, request.SourceTrust);
        Assert.Equal(Bazaar.Contracts.Gc.AuthorKind.System, request.AuthorKind);
        Assert.Equal(_route.InboxGcId, request.GcId);
        Assert.Null(request.Message);
        Assert.DoesNotContain("secret", request.PayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain("private subject", request.PayloadJson, StringComparison.Ordinal);
        Assert.Contains("sender.example", request.PayloadJson, StringComparison.Ordinal);
        Assert.Contains("mail_message_id", request.PayloadJson, StringComparison.Ordinal);
        Assert.Equal("mail:" + Assert.Single(store.States).Key.ToString("N"), request.ClientMsgId);
    }

    [Theory]
    [InlineData("Carol <carol@Sender.Example>", "sender.example")]
    [InlineData("carol@sender.example", "sender.example")]
    [InlineData("\"x@y\" <a@b.example.>", "b.example")]
    [InlineData("nobody", null)]
    [InlineData("a@localhost", null)]
    [InlineData("a@bad domain.example", null)]
    [InlineData(null, null)]
    public void The_sender_domain_is_read_from_the_header_or_is_null(string? from, string? expected) =>
        Assert.Equal(expected, InboundDeliverySink.SenderDomainOf(from));

    [Fact]
    public void An_unknown_auth_word_shape_reads_as_none()
    {
        var parsed = Samples.Parsed() with { AuthenticationResults = new Dictionary<string, string> { ["Authentication-Results"] = "mx; spf=<script>; dkim=pass" } };

        Assert.Equal(["spf=none", "dkim=pass", "dmarc=none"], InboundDeliverySink.ScreenCodesOf(parsed));
    }
}
