using Bazaar.Contracts.Gc;
using Bazaar.LoopGuard.Abstractions;
using Bazaar.Server.Agents.LoopGuard;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Mentions;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Mentions;
using Bazaar.Souls.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Tests.Agents.Turns.Posting;

/// <summary>The GC-backed agent post sink over a recording fake of <see cref="IGcLogWriter"/>.</summary>
public sealed class GcAgentPostSinkTests
{
    private static readonly Guid _agentId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid _gcId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid _turnId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid _owner = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly Guid _ana = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly Guid _ben = Guid.Parse("88888888-8888-8888-8888-888888888888");
    private static readonly Guid _carl = Guid.Parse("99999999-9999-9999-9999-999999999999");
    private static readonly SoulRef _soul = new(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), 3);

    private static ISoulBindings Souls => new FixedSoulBindings(_agentId, _soul);

    [Fact]
    public async Task A_post_is_stamped_with_the_agents_current_soul_version()
    {
        var log = new RecordingGcLogWriter();
        var sink = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), Souls);

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Stamped.", TestContext.Current.CancellationToken);

        Assert.Equal(_soul, Assert.Single(log.Requests).Soul);
    }

    [Fact]
    public async Task A_post_over_the_message_byte_cap_is_refused_and_the_limit_can_only_tighten()
    {
        var log = new RecordingGcLogWriter();
        var ct = TestContext.Current.CancellationToken;
        var gc = _gcId.ToString("D");

        // Multi-byte text: 20,000 characters is 40,000 bytes, over the 32 KiB ceiling although under the old 64K-character cap.
        var plain = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), Souls);
        await Assert.ThrowsAsync<ArgumentException>(() => plain.PostAsync(_agentId, _turnId, gc, new string('\u00e9', 20_000), ct));

        // A tighter setting applies; a looser one is held at the ceiling.
        var tight = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), Souls, limit: new FixedLimit(10));
        await Assert.ThrowsAsync<ArgumentException>(() => tight.PostAsync(_agentId, _turnId, gc, "more than ten bytes", ct));
        var loose = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), Souls, limit: new FixedLimit(int.MaxValue));
        await Assert.ThrowsAsync<ArgumentException>(() => loose.PostAsync(_agentId, _turnId, gc, new string('a', GcLimits.MaxMessageBytes + 1), ct));
        Assert.Empty(log.Requests);

        await plain.PostAsync(_agentId, _turnId, gc, new string('a', GcLimits.MaxMessageBytes), ct);
        Assert.Single(log.Requests);
    }

    private sealed class FixedLimit(int bytes) : IGcMessageLimit
    {
        public ValueTask<int> MaxBytesAsync(CancellationToken ct) => ValueTask.FromResult(bytes);
    }

    [Fact]
    public async Task Refs_travel_in_the_append_request_and_unwritable_ones_are_dropped()
    {
        var log = new RecordingGcLogWriter();
        var sink = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), Souls);
        var many = Enumerable.Range(0, 25).Select(i => new AgentPostRef("gc", "g" + i, "{}"));
        AgentPostRef[] refs =
        [
            new("task", "t1", "{\"title\":\"T\",\"state\":\"ready\"}"), new("task", "t1", "{}"), new("blob", "hash", "{}"), new("nope", "x"),
            new("pr", ""), new("vault_doc", new string('p', 301)), new("pr", "https://example.test/pr/1", " "), .. many,
        ];

        var result = await sink.PostWithRefsAsync(_agentId, _turnId, _gcId.ToString("D"), "With refs.", new AgentPostOrigin(null, null), refs, TestContext.Current.CancellationToken);

        var sent = Assert.Single(log.Requests).Refs;
        Assert.Equal(AppendRef.MaxPerMessage, sent.Count);
        Assert.Equal(("task", "t1", "{\"title\":\"T\",\"state\":\"ready\"}"), (sent[0].Kind, sent[0].Id, sent[0].SnapshotJson));
        Assert.Equal(("pr", "https://example.test/pr/1", "{}"), (sent[1].Kind, sent[1].Id, sent[1].SnapshotJson));
        Assert.DoesNotContain(sent, r => r.Kind is "blob" or "nope");
        Assert.True(result.Seq > 0);
    }

    [Fact]
    public async Task A_post_carries_the_turn_id_so_the_message_row_links_to_the_turn()
    {
        var log = new RecordingGcLogWriter();
        var sink = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), Souls);

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Linked.", TestContext.Current.CancellationToken);

        Assert.Equal(_turnId, Assert.Single(log.Requests).TurnId);
    }

    [Fact]
    public async Task An_unbound_agent_is_refused_and_the_guard_does_not_count_the_refused_post()
    {
        var log = new RecordingGcLogWriter();
        var guard = new ScriptedLoopGuard();
        var sink = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), guard, new FixedSoulBindings(Guid.NewGuid(), _soul));

        await Assert.ThrowsAsync<AgentPostUnboundException>(
            () => sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "No identity.", TestContext.Current.CancellationToken));

        Assert.Empty(log.Requests);
        Assert.Empty(guard.Events);
    }

    [Fact]
    public async Task With_the_binding_requirement_off_an_unbound_agent_posts_without_a_stamp()
    {
        var log = new RecordingGcLogWriter();
        var sink = new GcAgentPostSink(
            log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), new FixedSoulBindings(Guid.NewGuid(), _soul),
            options: new GcAgentPostOptions { RequireSoulBinding = false });

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Onboarding.", TestContext.Current.CancellationToken);

        Assert.Null(Assert.Single(log.Requests).Soul);
    }

    [Fact]
    public async Task A_loop_trip_is_handed_to_the_trip_handler_before_the_post_is_refused()
    {
        var log = new RecordingGcLogWriter();
        var trips = new RecordingTripHandler();
        var verdict = GuardVerdict.Trip(GuardKind.PingPong, "ana and ben alternate", [_agentId.ToString("D"), _ana.ToString("D")]);
        var sink = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(verdict), Souls, trips: trips);

        await Assert.ThrowsAsync<AgentPostRefusedException>(
            () => sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Again.", TestContext.Current.CancellationToken));

        var trip = Assert.Single(trips.Trips);
        Assert.Equal(_gcId, trip.GcId);
        Assert.Equal("ping_pong", trip.Kind);
        Assert.Equal("ana and ben alternate", trip.Reason);
        Assert.Equal(new[] { _agentId, _ana }.Order(), trip.AgentIds);
        Assert.Empty(log.Requests);
    }

    [Theory]
    [InlineData(GuardKind.PingPong, "ping_pong")]
    [InlineData(GuardKind.MentionDepth, "mention_depth")]
    [InlineData(GuardKind.WakesPerHour, "wakes_per_hour")]
    [InlineData(GuardKind.ThreadAgentMessages, "thread_agent_messages")]
    [InlineData(GuardKind.RepeatToolCall, "repeat_tool_call")]
    public void Every_guard_has_a_snake_case_name_for_guard_event(GuardKind kind, string name) =>
        Assert.Equal(name, GcAgentPostSink.GuardKindName(kind));

    [Fact]
    public async Task A_post_reaches_the_log_writer_once_with_the_agent_author_gc_and_text()
    {
        var log = new RecordingGcLogWriter();
        var sink = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), Souls);

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Here is my answer.", TestContext.Current.CancellationToken);

        var request = Assert.Single(log.Requests);
        Assert.Equal(_gcId, request.GcId);
        Assert.Equal(GcEventKinds.Message, request.Kind);
        Assert.Equal(AuthorKind.Agent, request.AuthorKind);
        Assert.Equal(_agentId, request.AuthorId);
        Assert.Equal(SourceTrust.Agent, request.SourceTrust);
        Assert.Null(request.SessionId);
        Assert.Empty(request.Mentions);
        Assert.Equal(GcAgentPostSink.ClientMsgId(_turnId, "Here is my answer."), request.ClientMsgId);
    }

    [Fact]
    public async Task The_body_is_sealed_before_it_reaches_the_writer()
    {
        var log = new RecordingGcLogWriter();
        var codec = new PlaintextGcBodyCodec();
        var sink = new GcAgentPostSink(log, codec, new ScriptedLoopGuard(), Souls);

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Sealed text.", TestContext.Current.CancellationToken);

        var body = Assert.Single(log.Requests).Message;
        Assert.NotNull(body);
        Assert.Equal(PlaintextGcBodyCodec.PlaintextKeyId, body.KeyId);
        Assert.Equal("Sealed text.", await codec.OpenAsync(body.BodyCiphertext, body.KeyId, body.Nonce, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_retry_of_the_same_turn_and_text_uses_the_same_client_message_id_and_is_a_duplicate()
    {
        var log = new RecordingGcLogWriter();
        var sink = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), Souls);

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Same text.", TestContext.Current.CancellationToken);
        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Same text.", TestContext.Current.CancellationToken);

        Assert.Equal(2, log.Requests.Count);
        Assert.Equal(log.Requests[0].ClientMsgId, log.Requests[1].ClientMsgId);
        Assert.Equal(1, log.AcceptedCount);
        Assert.Equal(1, log.DuplicateCount);
    }

    [Fact]
    public async Task A_different_text_in_the_same_turn_is_not_swallowed_as_a_duplicate()
    {
        var log = new RecordingGcLogWriter();
        var sink = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), Souls);

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "First.", TestContext.Current.CancellationToken);
        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Second.", TestContext.Current.CancellationToken);

        Assert.NotEqual(log.Requests[0].ClientMsgId, log.Requests[1].ClientMsgId);
        Assert.Equal(2, log.AcceptedCount);
        Assert.Equal(0, log.DuplicateCount);
    }

    [Fact]
    public void The_client_message_id_stays_within_the_writer_limit()
    {
        var id = GcAgentPostSink.ClientMsgId(_turnId, new string('x', 10_000));

        Assert.True(id.Length <= AppendRequest.MaxClientMsgIdLength);
        Assert.StartsWith(GcAgentPostSink.ClientMsgIdPrefix, id, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_post_to_a_malformed_gc_id_is_refused_before_it_reaches_the_writer()
    {
        var log = new RecordingGcLogWriter();
        var sink = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), Souls);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            sink.PostAsync(_agentId, _turnId, "not-a-guid", "Text.", TestContext.Current.CancellationToken));
        Assert.Empty(log.Requests);
    }

    [Fact]
    public async Task An_empty_post_is_refused_before_it_reaches_the_writer()
    {
        var log = new RecordingGcLogWriter();
        var sink = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), Souls);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "   ", TestContext.Current.CancellationToken));
        Assert.Empty(log.Requests);
    }

    [Fact]
    public async Task A_tripped_guard_refuses_the_post_and_appends_nothing()
    {
        var log = new RecordingGcLogWriter();
        var guard = new ScriptedLoopGuard(GuardVerdict.Trip(GuardKind.PingPong, "Two agents alternated.", [_agentId.ToString("D")]));
        var directory = new FixedDirectory(new GcMentionRoster(_owner, [new GcMentionMember(_ana, "ana")]));
        var sink = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), guard, Souls, directory, new RecordingInboxWriter());

        var refused = await Assert.ThrowsAsync<AgentPostRefusedException>(() =>
            sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Hi @ana", TestContext.Current.CancellationToken));

        Assert.Equal(GuardKind.PingPong, refused.GuardKind);
        Assert.Equal("Two agents alternated.", refused.Reason);
        Assert.Empty(log.Requests);
        Assert.Equal(1, directory.Loads); // Mentions are read (never written) before the guard, because the chain depth needs them.
    }

    [Fact]
    public async Task The_guard_sees_the_post_as_an_agent_message_in_the_gc_at_depth_zero()
    {
        var guard = new ScriptedLoopGuard();
        var sink = new GcAgentPostSink(new RecordingGcLogWriter(), new PlaintextGcBodyCodec(), guard, Souls);

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Text.", TestContext.Current.CancellationToken);

        var seen = Assert.Single(guard.Events);
        Assert.Equal(new AgentMessage(_gcId, _agentId.ToString("D"), 0), seen);
    }

    [Fact]
    public async Task A_chain_of_mentions_gets_one_hop_deeper_each_post_and_trips_past_the_limit()
    {
        var ct = TestContext.Current.CancellationToken;
        var gc = _gcId.ToString("D");
        var log = new RecordingGcLogWriter();
        var directory = new FixedDirectory(new GcMentionRoster(_owner, [new GcMentionMember(_ana, "ana")]));
        var guard = new LoopGuardFacade(TimeProvider.System, new LoopGuardOptions { MentionDepth = 2, PingPongLimit = 100, ThreadAgentMessages = 100 });
        var trips = new RecordingTrips();
        var sink = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), guard, Souls, directory, new RecordingInboxWriter(), trips);

        // A person's line (not in the ledger) woke the first turn: depth 1. Each later turn is woken by the previous post.
        await sink.PostAsync(_agentId, Guid.NewGuid(), gc, "one @ana", new AgentPostOrigin(_gcId, 100), ct);
        await sink.PostAsync(_agentId, Guid.NewGuid(), gc, "two @ana", new AgentPostOrigin(_gcId, 1), ct);
        var refused = await Assert.ThrowsAsync<AgentPostRefusedException>(() =>
            sink.PostAsync(_agentId, Guid.NewGuid(), gc, "three @ana", new AgentPostOrigin(_gcId, 2), ct));

        Assert.Equal(GuardKind.MentionDepth, refused.GuardKind);
        Assert.Equal(2, log.AcceptedCount);
        Assert.Equal("mention_depth", Assert.Single(trips.Trips).Kind);
    }

    [Fact]
    public async Task A_post_with_no_mention_ends_the_chain_and_a_line_in_another_gc_does_not_count()
    {
        var ct = TestContext.Current.CancellationToken;
        var gc = _gcId.ToString("D");
        var guard = new ScriptedLoopGuard();
        var directory = new FixedDirectory(new GcMentionRoster(_owner, [new GcMentionMember(_ana, "ana")]));
        var sink = new GcAgentPostSink(new RecordingGcLogWriter(), new PlaintextGcBodyCodec(), guard, Souls, directory, new RecordingInboxWriter());

        await sink.PostAsync(_agentId, Guid.NewGuid(), gc, "hand over @ana", new AgentPostOrigin(null, null), ct);
        await sink.PostAsync(_agentId, Guid.NewGuid(), gc, "no mention", new AgentPostOrigin(_gcId, 1), ct);
        await sink.PostAsync(_agentId, Guid.NewGuid(), gc, "again @ana", new AgentPostOrigin(Guid.NewGuid(), 1), ct);

        Assert.Equal([1, 0, 1], guard.Events.Cast<AgentMessage>().Select(e => e.MentionDepth));
    }

    private sealed class RecordingTrips : ILoopTripHandler
    {
        public List<LoopTrip> Trips { get; } = [];

        public Task HandleAsync(LoopTrip trip, CancellationToken cancellationToken)
        {
            Trips.Add(trip);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Accepted_mentions_reach_the_append_request_and_write_one_inbox_row_each()
    {
        var log = new RecordingGcLogWriter();
        var inbox = new RecordingInboxWriter();
        var directory = new FixedDirectory(new GcMentionRoster(_owner, [new GcMentionMember(_ana, "ana"), new GcMentionMember(_ben, "ben")]));
        var sink = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), Souls, directory, inbox);

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Hi @ana, ping @ben and @Ana.", TestContext.Current.CancellationToken);

        var request = Assert.Single(log.Requests);
        Assert.Equal(new[] { _ana, _ben }, request.Mentions);
        var row = Assert.Single(inbox.Written, r => r.PrincipalId == _ana);
        Assert.Equal((_gcId, 1L, InboxReason.Mention), (row.GcId, row.Seq, row.Reason));
        Assert.Contains(inbox.Written, r => r.PrincipalId == _ben && r.Seq == 1L);
        Assert.Equal(2, inbox.Written.Count);
    }

    [Fact]
    public async Task A_mention_of_a_name_that_is_not_an_active_member_is_plain_text()
    {
        var log = new RecordingGcLogWriter();
        var inbox = new RecordingInboxWriter();
        var directory = new FixedDirectory(new GcMentionRoster(_owner, [new GcMentionMember(_ana, "ana")]));
        var sink = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), Souls, directory, inbox);

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Cc @carl and @ana.", TestContext.Current.CancellationToken);

        Assert.Equal(new[] { _ana }, Assert.Single(log.Requests).Mentions);
        Assert.DoesNotContain(inbox.Written, r => r.PrincipalId == _carl);
    }

    [Fact]
    public async Task A_self_mention_is_kept_on_the_message_but_writes_no_inbox_row()
    {
        var log = new RecordingGcLogWriter();
        var inbox = new RecordingInboxWriter();
        var directory = new FixedDirectory(new GcMentionRoster(_owner, [new GcMentionMember(_agentId, "me")]));
        var sink = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), Souls, directory, inbox);

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Note to @me.", TestContext.Current.CancellationToken);

        Assert.Equal(new[] { _agentId }, Assert.Single(log.Requests).Mentions);
        Assert.Empty(inbox.Written);
    }

    [Fact]
    public async Task Without_a_directory_the_post_carries_no_mentions_and_writes_no_inbox_rows()
    {
        var log = new RecordingGcLogWriter();
        var sink = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), Souls);

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Hi @ana.", TestContext.Current.CancellationToken);

        Assert.Empty(Assert.Single(log.Requests).Mentions);
    }

    [Fact]
    public async Task A_retry_with_mentions_is_a_duplicate_and_writes_the_same_inbox_rows_again()
    {
        var log = new RecordingGcLogWriter();
        var inbox = new RecordingInboxWriter();
        var directory = new FixedDirectory(new GcMentionRoster(_owner, [new GcMentionMember(_ana, "ana")]));
        var sink = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), Souls, directory, inbox);

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Hi @ana.", TestContext.Current.CancellationToken);
        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Hi @ana.", TestContext.Current.CancellationToken);

        Assert.Equal(1, log.AcceptedCount);
        Assert.Equal(1, log.DuplicateCount);
        Assert.Equal(2, inbox.Written.Count);
        Assert.All(inbox.Written, r => Assert.Equal((_ana, 1L), (r.PrincipalId, r.Seq)));
    }

    [Fact]
    public void A_directory_without_an_inbox_writer_is_refused_at_construction()
    {
        var directory = new FixedDirectory(new GcMentionRoster(_owner, []));

        Assert.Throws<ArgumentException>(() =>
            new GcAgentPostSink(new RecordingGcLogWriter(), new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), Souls, directory));
    }

    [Fact]
    public void A_sink_without_a_loop_guard_cannot_be_built()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new GcAgentPostSink(new RecordingGcLogWriter(), new PlaintextGcBodyCodec(), null!, Souls));
    }

    [Fact]
    public void The_soul_binding_requirement_is_on_by_default_and_the_operator_can_turn_it_off()
    {
        static GcAgentPostOptions Resolve(Dictionary<string, string?> settings)
        {
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
            services.AddGcAgentPostSink();
            using var provider = services.BuildServiceProvider();
            return provider.GetRequiredService<GcAgentPostOptions>();
        }

        Assert.True(Resolve([]).RequireSoulBinding);
        Assert.False(Resolve(new() { ["Bazaar:Gc:AgentPost:RequireSoulBinding"] = "false" }).RequireSoulBinding);
    }

    [Fact]
    public void The_registration_provides_the_sink_and_keeps_an_existing_one()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IGcLogWriter>(new RecordingGcLogWriter());
        services.AddSingleton<IGcBodyCodec, PlaintextGcBodyCodec>();
        services.AddSingleton<ILoopGuard>(new LoopGuardFacade(TimeProvider.System));
        services.AddSingleton(Souls);
        // The default mention directory and inbox writer take the shared data source. Nothing connects here.
        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost"));
        services.AddGcAgentPostSink();
        services.AddGcAgentPostSink();

        using var provider = services.BuildServiceProvider();
        Assert.IsType<GcAgentPostSink>(provider.GetRequiredService<IAgentPostSink>());
        Assert.Single(services, d => d.ServiceType == typeof(IAgentPostSink));
    }

    [Fact]
    public void Without_a_loop_guard_the_registered_sink_cannot_be_resolved()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IGcLogWriter>(new RecordingGcLogWriter());
        services.AddSingleton<IGcBodyCodec, PlaintextGcBodyCodec>();
        services.AddGcAgentPostSink();

        using var provider = services.BuildServiceProvider();
        Assert.ThrowsAny<InvalidOperationException>(() => provider.GetRequiredService<IAgentPostSink>());
    }

    private sealed class FixedSoulBindings(Guid agentId, SoulRef soul) : ISoulBindings
    {
        public ValueTask<SoulRef?> ResolveAsync(Guid id, CancellationToken cancellationToken) =>
            ValueTask.FromResult<SoulRef?>(id == agentId ? soul : null);

        public ValueTask<bool> IsValidStampAsync(Guid id, SoulRef stamp, CancellationToken cancellationToken) =>
            ValueTask.FromResult(id == agentId && stamp == soul);
    }

    private sealed class RecordingTripHandler : ILoopTripHandler
    {
        public List<LoopTrip> Trips { get; } = [];

        public Task HandleAsync(LoopTrip trip, CancellationToken cancellationToken)
        {
            Trips.Add(trip);
            return Task.CompletedTask;
        }
    }

    /// <summary>Records every append and answers a repeated (author, client message id) with the original, like the real writer.</summary>
    private static GcMentionRoster Roster() => new(_owner,
    [
        new GcMentionMember(_agentId, "me"),
        new GcMentionMember(_ana, "ana"),
        new GcMentionMember(_ben, "ben"),
        new GcMentionMember(_carl, "carl"),
    ]);

    private static (GcAgentPostSink Sink, RecordingGcLogWriter Log, RecordingInboxWriter Inbox, InMemoryBroadcastRateCounter Counter) BroadcastSink(
        BroadcastLimits? limits, bool withCounter = true)
    {
        var log = new RecordingGcLogWriter();
        var inbox = new RecordingInboxWriter();
        var counter = new InMemoryBroadcastRateCounter();
        var service = new BroadcastMentionService(limits is null ? null : new FixedLimits(limits), withCounter ? counter : null);
        var sink = new GcAgentPostSink(log, new PlaintextGcBodyCodec(), new ScriptedLoopGuard(), Souls,
            new FixedDirectory(Roster()), inbox, broadcast: service);
        return (sink, log, inbox, counter);
    }

    [Fact]
    public async Task An_agent_at_here_mentions_every_other_active_member_and_wakes_them_with_ordinary_mention_rows()
    {
        var (sink, log, inbox, counter) = BroadcastSink(new BroadcastLimits(BroadcastPolicy.OwnerAndAgentsRateLimited, 2));

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Heads up @here, build is red.", TestContext.Current.CancellationToken);

        Assert.Equal(new[] { _ana, _ben, _carl }.Order(), Assert.Single(log.Requests).Mentions.Order());
        Assert.Equal(new[] { _ana, _ben, _carl }.Order(), inbox.Written.Select(r => r.PrincipalId).Order());
        Assert.All(inbox.Written, r => Assert.Equal(InboxReason.Mention, r.Reason));
        Assert.Equal(1, counter.CountInLastHour(_gcId, _agentId));
    }

    [Fact]
    public async Task An_agent_broadcast_over_the_hourly_rate_is_posted_as_plain_text_with_no_mentions()
    {
        var (sink, log, inbox, counter) = BroadcastSink(new BroadcastLimits(BroadcastPolicy.OwnerAndAgentsRateLimited, 1));
        var ct = TestContext.Current.CancellationToken;
        var gc = _gcId.ToString("D");

        await sink.PostAsync(_agentId, _turnId, gc, "First @all.", ct);
        await sink.PostAsync(_agentId, Guid.NewGuid(), gc, "Second @all, over the limit.", ct);

        Assert.Equal(2, log.Requests.Count);
        Assert.Equal(3, log.Requests[0].Mentions.Count);
        Assert.Empty(log.Requests[1].Mentions);
        Assert.Equal(3, inbox.Written.Count);
        Assert.Equal(1, counter.CountInLastHour(_gcId, _agentId));
    }

    [Fact]
    public async Task An_over_limit_broadcast_still_keeps_the_ordinary_mentions_in_the_same_post()
    {
        var (sink, log, inbox, _) = BroadcastSink(new BroadcastLimits(BroadcastPolicy.OwnerAndAgentsRateLimited, 0));

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "@all and @ana please look.", TestContext.Current.CancellationToken);

        Assert.Equal(_ana, Assert.Single(Assert.Single(log.Requests).Mentions));
        Assert.Equal(_ana, Assert.Single(inbox.Written).PrincipalId);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task An_owner_only_policy_or_a_missing_settings_or_counter_source_falls_back_to_owner_only(bool ownerOnlyPolicy, bool noLimits)
    {
        var limits = noLimits ? null : new BroadcastLimits(ownerOnlyPolicy ? BroadcastPolicy.OwnerOnly : BroadcastPolicy.OwnerAndAgentsRateLimited, 5);
        var (sink, log, inbox, _) = BroadcastSink(limits);

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "@here anyone?", TestContext.Current.CancellationToken);

        Assert.Empty(Assert.Single(log.Requests).Mentions);
        Assert.Empty(inbox.Written);
    }

    [Fact]
    public async Task A_missing_rate_counter_makes_agent_broadcasts_owner_only()
    {
        var (sink, log, inbox, _) = BroadcastSink(new BroadcastLimits(BroadcastPolicy.OwnerAndAgentsRateLimited, 5), withCounter: false);

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "@all hello", TestContext.Current.CancellationToken);

        Assert.Empty(Assert.Single(log.Requests).Mentions);
        Assert.Empty(inbox.Written);
    }

    [Fact]
    public async Task A_broadcast_in_a_code_span_is_plain_text_and_uses_no_rate()
    {
        var (sink, log, _, counter) = BroadcastSink(new BroadcastLimits(BroadcastPolicy.OwnerAndAgentsRateLimited, 2));

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "Use `@here` to ping.", TestContext.Current.CancellationToken);

        Assert.Empty(Assert.Single(log.Requests).Mentions);
        Assert.Equal(0, counter.CountInLastHour(_gcId, _agentId));
    }

    [Fact]
    public async Task A_retried_broadcast_post_is_not_counted_twice()
    {
        var (sink, _, _, counter) = BroadcastSink(new BroadcastLimits(BroadcastPolicy.OwnerAndAgentsRateLimited, 5));
        var ct = TestContext.Current.CancellationToken;

        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "@here once", ct);
        await sink.PostAsync(_agentId, _turnId, _gcId.ToString("D"), "@here once", ct);

        Assert.Equal(1, counter.CountInLastHour(_gcId, _agentId));
    }

    private sealed class FixedLimits(BroadcastLimits limits) : IBroadcastLimitSource
    {
        public ValueTask<BroadcastLimits> GetAsync(CancellationToken ct) => ValueTask.FromResult(limits);
    }

    private sealed class RecordingGcLogWriter : IGcLogWriter
    {
        private readonly Dictionary<(Guid Author, string ClientMsgId), AppendResult> _seen = [];
        private long _seq;

        public List<AppendRequest> Requests { get; } = [];

        public int AcceptedCount { get; private set; }

        public int DuplicateCount { get; private set; }

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            if (_seen.TryGetValue((request.AuthorId, request.ClientMsgId), out var original))
            {
                DuplicateCount++;
                return Task.FromResult(original with { Duplicate = true });
            }

            AcceptedCount++;
            var result = new AppendResult(request.GcId, ++_seq, Guid.NewGuid(), Duplicate: false, DateTimeOffset.UnixEpoch);
            _seen[(request.AuthorId, request.ClientMsgId)] = result;
            return Task.FromResult(result);
        }

        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) =>
            throw new NotSupportedException("The sink appends one event at a time.");
    }

    /// <summary>Returns one fixed verdict and records each event.</summary>
    private sealed class ScriptedLoopGuard(GuardVerdict? verdict = null) : ILoopGuard
    {
        public List<LoopEvent> Events { get; } = [];

        public GuardVerdict Check(LoopEvent loopEvent)
        {
            Events.Add(loopEvent);
            return verdict ?? GuardVerdict.Ok;
        }

        public bool ScoredWakeWithinCap(string agentId) => true;
    }

    /// <summary>Returns a fixed roster and counts the loads.</summary>
    private sealed class FixedDirectory(GcMentionRoster roster) : IGcMentionDirectory
    {
        public int Loads { get; private set; }

        public Task<GcMentionRoster> LoadAsync(Guid gcId, CancellationToken ct)
        {
            Loads++;
            return Task.FromResult(roster);
        }
    }

    /// <summary>Records every inbox row written.</summary>
    private sealed class RecordingInboxWriter : IInboxRowWriter
    {
        public List<InboxRow> Written { get; } = [];

        public Task<int> WriteAsync(IReadOnlyList<InboxRow> rows, CancellationToken ct)
        {
            Written.AddRange(rows);
            return Task.FromResult(rows.Count);
        }

        public Task<int> WriteAsync(System.Data.Common.DbTransaction tx, IReadOnlyList<InboxRow> rows, CancellationToken ct) =>
            throw new NotSupportedException("The sink writes inbox rows outside the append transaction.");
    }
}
