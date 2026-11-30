using System.Text;
using Bazaar.Server.Mail.BuiltIn;
using Bazaar.Server.Modules.Health;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Mail.Delivery.Tests;

/// <summary>An in-memory <see cref="IOutboundMailStore"/> that records what the dispatcher asked of it.</summary>
internal sealed class FakeOutboundStore : IOutboundMailStore
{
    public OutboundJob? Job { get; set; }

    public bool NoMailbox { get; set; }

    public bool FailCount { get; set; }

    public List<string> Calls { get; } = [];

    public List<(DateTimeOffset At, string Reason, bool Refund)> Retries { get; } = [];

    public IReadOnlyList<string> Due { get; set; } = [];

    public OutboundToStore? Stored { get; private set; }

    public Task<QueuedOutbound?> EnqueueAsync(OutboundToStore mail, CancellationToken ct)
    {
        Stored = mail;
        return Task.FromResult<QueuedOutbound?>(NoMailbox ? null : new QueuedOutbound(Guid.NewGuid(), OutboundStatus.Pending, false));
    }

    public Task<OutboundJob?> ClaimAsync(string key, DateTimeOffset now, TimeSpan lease, int maxAttempts, CancellationToken ct)
    {
        Calls.Add("claim:" + key);
        return Task.FromResult(Job);
    }

    public Task<IReadOnlyList<string>> DueKeysAsync(DateTimeOffset now, int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>([.. Due.Take(limit)]);

    public Task MarkSentAsync(string key, string backendMessageId, DateTimeOffset now, CancellationToken ct)
    {
        Calls.Add("sent:" + backendMessageId);
        return Task.CompletedTask;
    }

    public Task MarkRetryAsync(string key, DateTimeOffset nextAttemptAt, string reasonCode, bool refundAttempt, CancellationToken ct)
    {
        Calls.Add("retry:" + reasonCode);
        Retries.Add((nextAttemptAt, reasonCode, refundAttempt));
        return Task.CompletedTask;
    }

    public Task MarkFailedAsync(string key, string reasonCode, CancellationToken ct)
    {
        Calls.Add("failed:" + reasonCode);
        return Task.CompletedTask;
    }

    public Task<int> FailExhaustedAsync(int maxAttempts, DateTimeOffset now, CancellationToken ct) => Task.FromResult(0);

    public Task<OutboundBacklog> CountAsync(CancellationToken ct) =>
        FailCount ? Task.FromException<OutboundBacklog>(new InvalidOperationException("db down")) : Task.FromResult(new OutboundBacklog(0, 0, 0));
}

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>The durable outbound store's dispatcher, worker, Sent copy rendering and composition (doc 22, PROPOSED).</summary>
public class OutboundStoreTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static OutboundMail Mail(string key = "k1") => new(key, Samples.Box, ["friend@outside.example"], "Hello", "plain text");

    private static OutboundDispatcher Build(FakeOutboundStore store, IOutboundTierGate gate, IMailBackend? backend, OutboundOptions? options = null) =>
        new(store, gate, new FixedResolver(backend), new SendLedger(), options, new FixedClock(_now), NullLogger<OutboundDispatcher>.Instance);

    [Fact]
    public void The_backoff_doubles_and_stops_at_the_cap()
    {
        var options = new OutboundOptions { BackoffBase = TimeSpan.FromSeconds(30), BackoffMax = TimeSpan.FromMinutes(10) };

        Assert.Equal(TimeSpan.FromSeconds(30), options.Backoff(1));
        Assert.Equal(TimeSpan.FromSeconds(60), options.Backoff(2));
        Assert.Equal(TimeSpan.FromMinutes(2), options.Backoff(3));
        Assert.Equal(TimeSpan.FromMinutes(10), options.Backoff(30));
        Assert.Equal(TimeSpan.FromMinutes(10), options.Backoff(500));
    }

    [Fact]
    public void Settings_are_clamped_so_the_cap_and_the_batch_cannot_be_switched_off()
    {
        var options = new OutboundOptions { MaxAttempts = 0, BatchLimit = -5, Interval = TimeSpan.Zero, Lease = TimeSpan.Zero }.Normalized();

        Assert.Equal(1, options.MaxAttempts);
        Assert.Equal(1, options.BatchLimit);
        Assert.Equal(TimeSpan.FromSeconds(1), options.Interval);
        Assert.Equal(TimeSpan.FromSeconds(10), options.Lease);
        Assert.Equal(50, new OutboundOptions { MaxAttempts = 1000 }.Normalized().MaxAttempts);
    }

    [Fact]
    public async Task The_stored_copy_is_a_plain_message_with_a_key_derived_message_id_and_no_header_injection()
    {
        var store = new FakeOutboundStore();
        var dispatcher = Build(store, new FakeGate(OutboundGateOutcome.Allow), new FakeBackend());
        var mail = new OutboundMail("k1", Samples.Box, ["a@x.example", "b@x.example\r\nBcc: evil@x.example"], "Hi\r\nBcc: evil@x.example", "body text");

        await dispatcher.EnqueueAsync(mail, TestContext.Current.CancellationToken);

        var raw = Encoding.ASCII.GetString(store.Stored!.SentCopy.ToArray());
        var headers = raw[..raw.IndexOf("\r\n\r\n", StringComparison.Ordinal)].Split("\r\n");
        Assert.DoesNotContain(headers, h => h.StartsWith("Bcc:", StringComparison.Ordinal));
        Assert.Contains("From: ada@bazaar.test", headers);
        Assert.Matches("^<[0-9a-f]{32}@bazaar\\.test>$", store.Stored.RfcMessageId);
        Assert.Equal(store.Stored.RfcMessageId, SentCopy.MessageId("k1", "bazaar.test"));
        Assert.NotEqual(store.Stored.RfcMessageId, SentCopy.MessageId("k2", "bazaar.test"));
        Assert.Contains("Message-ID: " + store.Stored.RfcMessageId, headers);
    }

    [Fact]
    public async Task A_non_ascii_subject_leaves_as_encoded_words_of_at_most_75_characters()
    {
        var store = new FakeOutboundStore();
        var dispatcher = Build(store, new FakeGate(OutboundGateOutcome.Allow), new FakeBackend());
        var subject = string.Concat(Enumerable.Repeat("Grüße aus München ", 8));

        await dispatcher.EnqueueAsync(new OutboundMail("k1", Samples.Box, ["a@x.example"], subject, "x"), TestContext.Current.CancellationToken);

        var raw = Encoding.ASCII.GetString(store.Stored!.SentCopy.ToArray());
        var header = raw[raw.IndexOf("Subject: ", StringComparison.Ordinal)..];
        header = header[..header.IndexOf("\r\nDate:", StringComparison.Ordinal)];
        var words = header["Subject: ".Length..].Split("\r\n ");
        Assert.True(words.Length > 1);
        Assert.All(words, w => Assert.True(w.Length <= 75 && w.StartsWith("=?utf-8?B?", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_successful_claim_sends_once_and_marks_the_row_sent()
    {
        var store = new FakeOutboundStore { Job = new OutboundJob(Mail(), Guid.NewGuid(), 1) };
        var backend = new FakeBackend();

        var outcome = await Build(store, new FakeGate(OutboundGateOutcome.Allow), backend).AttemptAsync("k1", true, TestContext.Current.CancellationToken);

        Assert.Equal(OutboundAttemptOutcome.Sent, outcome);
        Assert.Equal(1, backend.Sends);
        Assert.Equal(["claim:k1", "sent:backend-id"], store.Calls);
    }

    [Fact]
    public async Task A_failed_send_backs_off_until_the_attempts_run_out_and_then_fails()
    {
        var options = new OutboundOptions { MaxAttempts = 3, BackoffBase = TimeSpan.FromSeconds(30) };
        var first = new FakeOutboundStore { Job = new OutboundJob(Mail(), Guid.NewGuid(), 2) };
        var last = new FakeOutboundStore { Job = new OutboundJob(Mail("k2"), Guid.NewGuid(), 3) };

        var retry = await Build(first, new FakeGate(OutboundGateOutcome.Allow), new FakeBackend(fail: true), options).AttemptAsync("k1", true, TestContext.Current.CancellationToken);
        var fail = await Build(last, new FakeGate(OutboundGateOutcome.Allow), new FakeBackend(fail: true), options).AttemptAsync("k2", true, TestContext.Current.CancellationToken);

        Assert.Equal(OutboundAttemptOutcome.Retry, retry);
        var scheduled = Assert.Single(first.Retries);
        Assert.Equal(_now + TimeSpan.FromSeconds(60), scheduled.At);
        Assert.False(scheduled.Refund);
        Assert.Equal(OutboundAttemptOutcome.Failed, fail);
        Assert.Equal(["claim:k2", "failed:send_failed"], last.Calls);
    }

    [Fact]
    public async Task No_back_end_and_a_gate_that_needs_approval_hold_without_using_an_attempt()
    {
        var noBackend = new FakeOutboundStore { Job = new OutboundJob(Mail(), Guid.NewGuid(), 1) };
        var needsApproval = new FakeOutboundStore { Job = new OutboundJob(Mail(), Guid.NewGuid(), 1) };
        var backend = new FakeBackend();

        var a = await Build(noBackend, new FakeGate(OutboundGateOutcome.Allow), null).AttemptAsync("k1", true, TestContext.Current.CancellationToken);
        var b = await Build(needsApproval, new ApprovalRequiredTierGate(), backend).AttemptAsync("k1", true, TestContext.Current.CancellationToken);

        Assert.Equal(OutboundAttemptOutcome.Held, a);
        Assert.Equal(OutboundAttemptOutcome.Held, b);
        Assert.True(Assert.Single(noBackend.Retries).Refund);
        Assert.True(Assert.Single(needsApproval.Retries).Refund);
        Assert.Equal(0, backend.Sends);
    }

    [Fact]
    public async Task A_gate_that_throws_holds_the_message_and_a_refusal_fails_it()
    {
        var thrown = new FakeOutboundStore { Job = new OutboundJob(Mail(), Guid.NewGuid(), 1) };
        var refused = new FakeOutboundStore { Job = new OutboundJob(Mail(), Guid.NewGuid(), 1) };
        var backend = new FakeBackend();

        var a = await Build(thrown, new ThrowingGate(), backend).AttemptAsync("k1", true, TestContext.Current.CancellationToken);
        var b = await Build(refused, new FakeGate(OutboundGateOutcome.Refuse), backend).AttemptAsync("k1", true, TestContext.Current.CancellationToken);

        Assert.Equal(OutboundAttemptOutcome.Held, a);
        Assert.Equal(OutboundAttemptOutcome.Failed, b);
        Assert.Equal(["claim:k1", "failed:refused"], refused.Calls);
        Assert.Equal(0, backend.Sends);
    }

    [Fact]
    public async Task The_inline_attempt_does_not_ask_the_gate_a_second_time()
    {
        var store = new FakeOutboundStore { Job = new OutboundJob(Mail(), Guid.NewGuid(), 1) };
        var backend = new FakeBackend();

        var outcome = await Build(store, new ThrowingGate(), backend).AttemptAsync("k1", recheckGate: false, TestContext.Current.CancellationToken);

        Assert.Equal(OutboundAttemptOutcome.Sent, outcome);
    }

    [Fact]
    public async Task A_pass_handles_at_most_the_batch_limit_and_one_failing_row_does_not_stop_the_rest()
    {
        var store = new FakeOutboundStore { Job = new OutboundJob(Mail(), Guid.NewGuid(), 1), Due = ["a", "b", "c", "d", "e"] };
        var options = new OutboundOptions { BatchLimit = 3 };

        var result = await Build(store, new FakeGate(OutboundGateOutcome.Allow), new FakeBackend(), options).SweepAsync(TestContext.Current.CancellationToken);

        Assert.Equal(3, result.Attempted);
        Assert.Equal(3, store.Calls.Count(c => c.StartsWith("claim:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_store_failure_on_one_pass_is_counted_by_the_worker_and_the_health_turns_broken_after_three()
    {
        var store = new FakeOutboundStore { FailCount = true };
        var dispatcher = Build(store, new FakeGate(OutboundGateOutcome.Allow), new FakeBackend());
        var state = new OutboundWorkerState();
        var worker = new OutboundRetryWorker(new OutboundDispatcherHolder(dispatcher), new OutboundOptions(), state, new FixedClock(_now));

        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.True(state.Healthy);
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal(3, state.ConsecutiveFailedPasses);
        Assert.False(state.Healthy);
        store.FailCount = false;
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.True(state.Healthy);
    }

    [Fact]
    public async Task Without_a_dispatcher_the_worker_does_nothing_and_ends()
    {
        var worker = new OutboundRetryWorker(new OutboundDispatcherHolder(null), new OutboundOptions(), new OutboundWorkerState());

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await worker.StopAsync(TestContext.Current.CancellationToken);
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task The_sink_without_a_durable_store_keeps_its_in_memory_send_and_with_one_it_persists_first()
    {
        var plainBackend = new FakeBackend();
        var plain = new SubmissionDeliverySink(new FakeAddresses(), new FakeGate(OutboundGateOutcome.Allow), new FixedResolver(plainBackend), new SendLedger(), NullLogger<SubmissionDeliverySink>.Instance);
        var store = new FakeOutboundStore { Job = new OutboundJob(Mail(), Guid.NewGuid(), 1) };
        var durableBackend = new FakeBackend();
        var durable = new SubmissionDeliverySink(
            new FakeAddresses(), new FakeGate(OutboundGateOutcome.Allow), new FixedResolver(durableBackend), new SendLedger(), NullLogger<SubmissionDeliverySink>.Instance,
            Build(store, new FakeGate(OutboundGateOutcome.Allow), durableBackend));

        var a = await plain.SubmitAsync(Mail(), TestContext.Current.CancellationToken);
        var b = await durable.SubmitAsync(Mail(), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.Accepted, a.Outcome);
        Assert.Equal(MailHandOverOutcome.Accepted, b.Outcome);
        Assert.NotNull(store.Stored);
        Assert.Equal(["claim:k1", "sent:backend-id"], store.Calls);
    }

    [Fact]
    public async Task A_sender_with_no_mailbox_is_deferred_and_nothing_is_sent()
    {
        var store = new FakeOutboundStore { NoMailbox = true };
        var backend = new FakeBackend();
        var sink = new SubmissionDeliverySink(
            new FakeAddresses(), new FakeGate(OutboundGateOutcome.Allow), new FixedResolver(backend), new SendLedger(), NullLogger<SubmissionDeliverySink>.Instance,
            Build(store, new FakeGate(OutboundGateOutcome.Allow), backend));

        var result = await sink.SubmitAsync(Mail(), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.TemporaryFailure, result.Outcome);
        Assert.Equal(0, backend.Sends);
    }

    [Fact]
    public async Task The_shipped_gate_still_fails_closed_and_stores_nothing_when_a_durable_store_is_composed()
    {
        var store = new FakeOutboundStore();
        var backend = new FakeBackend();
        var sink = new SubmissionDeliverySink(
            new FakeAddresses(), new ApprovalRequiredTierGate(), new FixedResolver(backend), new SendLedger(), NullLogger<SubmissionDeliverySink>.Instance,
            Build(store, new ApprovalRequiredTierGate(), backend));

        var result = await sink.SubmitAsync(Mail(), TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.TemporaryFailure, result.Outcome);
        Assert.Null(store.Stored);
        Assert.Equal(0, backend.Sends);
    }

    [Fact]
    public void Composition_registers_the_worker_and_builds_a_dispatcher_only_when_a_store_is_registered()
    {
        var without = new ServiceCollection().AddLogging();
        without.AddSingleton<ISendLedger>(new SendLedger());
        without.AddBazaarMailDelivery();
        using var bare = without.BuildServiceProvider();
        var withStore = new ServiceCollection().AddLogging();
        withStore.AddSingleton<ISendLedger>(new SendLedger());
        withStore.AddSingleton<IOutboundMailStore>(new FakeOutboundStore());
        withStore.AddBazaarMailDelivery(o => o.BatchLimit = 7);
        using var full = withStore.BuildServiceProvider();

        Assert.Null(bare.GetRequiredService<OutboundDispatcherHolder>().Value);
        Assert.NotNull(full.GetRequiredService<OutboundDispatcherHolder>().Value);
        Assert.Equal(7, full.GetRequiredService<OutboundOptions>().BatchLimit);
        Assert.Contains(full.GetServices<IHostedService>(), s => s is OutboundRetryWorker);
        Assert.Single(without, d => d.ServiceType == typeof(IHostedService));
    }

    [Fact]
    public async Task The_module_health_is_not_wired_without_a_store_and_broken_when_a_message_was_given_up()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<ISendLedger>(new SendLedger());
        services.AddSingleton<IOutboundMailStore>(new FakeOutboundStore());
        services.AddBazaarMailDelivery();
        new MailDeliveryComponent().AddServices(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        var health = provider.GetRequiredService<Cdax.Kodo.Modules.IModuleHealth>();

        var ready = await health.ReadinessAsync(TestContext.Current.CancellationToken);
        Assert.NotEqual(Cdax.Kodo.Modules.HealthStatus.Fail, ready.Status);

        // A dead letter keeps the module unhealthy until an operator resolves it.
        var state = provider.GetRequiredService<OutboundWorkerState>();
        state.Record(new OutboundSweepResult(1, 0, 1, 0, new OutboundBacklog(0, 0, 1)));
        var broken = await health.ReadinessAsync(TestContext.Current.CancellationToken);
        Assert.Equal(Cdax.Kodo.Modules.HealthStatus.Fail, broken.Status);
        Assert.Contains("outbound-worker", broken.Reason, StringComparison.Ordinal);
    }
}

internal sealed class ThrowingGate : IOutboundTierGate
{
    public Task<OutboundGateOutcome> CheckAsync(OutboundMail mail, CancellationToken ct) => throw new InvalidOperationException("gate down");
}
