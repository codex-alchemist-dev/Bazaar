using System.Diagnostics;
using Bazaar.Load.Tests.Support;
using Bazaar.Server.Mail;
using Bazaar.Server.Mail.Generic;
using Bazaar.Server.Mail.MimeKit;
using MailKit.Security;

namespace Bazaar.Load.Tests.Mail;

/// <summary>
/// Load and chaos for the generic IMAP and SMTP back end (doc 22) against a loopback server that drops connections, stalls
/// and breaks mid-message. Nothing here reaches a real mail server. The invariants: a failed send is never recorded as sent,
/// a caller that cancels is released at once, and once the server is back every message goes out exactly once.
/// </summary>
[Collection(SerialLoadRun.Name)]
public sealed class MailChaosTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string _domain = "example.test";
    private const double _memoryBoundMib = 128;

    private sealed class FixedCredentials : IMailCredentialSource
    {
        public Task<MailCredential> GetAsync(MailboxRef box, CancellationToken ct) => Task.FromResult(new MailCredential("agent", "secret"));
    }

    private static (ImapSmtpBackend Backend, SendLedger Ledger) Backend(FakeMailServer server)
    {
        var ledger = new SendLedger();
        var options = new ImapSmtpOptions("127.0.0.1", server.Port, SecureSocketOptions.None, "127.0.0.1", server.Port, SecureSocketOptions.None);
        options.Validate(allowPlaintextLoopback: true);
        return (new ImapSmtpBackend("load", _domain, options, new FixedCredentials(), ledger, new MimeKitOutboundEncoder(), "Written by an AI agent.", TimeProvider.System), ledger);
    }

    private static OutboundMail Mail(int n, string? key = null) =>
        new(key ?? $"load-key-{n}", new MailboxRef(_domain, $"agent{n % 20}"), ["person@example.org"], $"Report {n}", "Body of the report.");

    [Fact]
    public async Task Ten_times_the_burst_of_sends_to_a_healthy_server_all_go_out_once_within_the_latency_bound()
    {
        await using var server = FakeMailServer.Start(MailServerMode.Healthy);
        var (backend, ledger) = Backend(server);
        var burst = LoadProfile.Tenfold(LoadProfile.IntendedMailBurst);
        var memory = MemoryWatch.Start();
        var samples = new LatencySamples();

        var receipts = await Task.WhenAll(Enumerable.Range(0, burst).Select(n => Task.Run(async () =>
        {
            var watch = Stopwatch.StartNew();
            var receipt = await backend.SendAsync(Mail(n), Ct);
            samples.Add(watch.Elapsed);
            return receipt;
        }, Ct)));

        TestContext.Current.SendDiagnosticMessage(samples.Summary($"{burst} concurrent sends"));
        Assert.Equal(burst, receipts.Select(r => r.IdempotencyKey).Distinct().Count());
        Assert.All(receipts, r => Assert.False(r.AlreadySent));
        Assert.Equal(burst, server.Delivered.Count);
        Assert.All(server.Delivered, d => Assert.Equal(1, d.Value));
        Assert.All(Enumerable.Range(0, burst), n => Assert.NotNull(ledger.Find($"load-key-{n}")));
        Assert.True(samples.Percentile(0.99) < 10_000, samples.Summary("send p99 over 10 s"));
        Assert.True(memory.GrowthMib() < _memoryBoundMib, $"managed memory grew {memory.GrowthMib():F1} MiB");
    }

    [Theory]
    [InlineData(MailServerMode.DropOnAccept)]
    [InlineData(MailServerMode.DropAfterGreeting)]
    [InlineData(MailServerMode.DropMidData)]
    public async Task A_server_that_drops_connections_fails_every_send_quickly_records_none_and_the_retry_sends_each_once(MailServerMode broken)
    {
        await using var server = FakeMailServer.Start(broken);
        var (backend, ledger) = Backend(server);
        var burst = LoadProfile.Tenfold(LoadProfile.IntendedMailBurst);
        var watch = Stopwatch.StartNew();

        var failures = await Task.WhenAll(Enumerable.Range(0, burst).Select(n => Task.Run(async () =>
        {
            try
            {
                await backend.SendAsync(Mail(n), Ct);
                return null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return ex;
            }
        }, Ct)));

        TestContext.Current.SendDiagnosticMessage($"{broken}: {burst} sends failed in {watch.ElapsedMilliseconds} ms");
        Assert.All(failures, Assert.NotNull);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"failing {burst} sends took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.All(Enumerable.Range(0, burst), n => Assert.Null(ledger.Find($"load-key-{n}"))); // a failed send is never recorded as sent
        Assert.Empty(server.Delivered);
        Assert.True(await Probe.UntilAsync(() => server.OpenNow == 0, TimeSpan.FromSeconds(5), Ct), $"{server.OpenNow} connections were left open");

        server.Mode = MailServerMode.Healthy;
        var receipts = await Task.WhenAll(Enumerable.Range(0, burst).Select(n => Task.Run(() => backend.SendAsync(Mail(n), Ct), Ct)));

        Assert.All(receipts, r => Assert.False(r.AlreadySent));
        Assert.Equal(burst, server.Delivered.Count);
        Assert.All(server.Delivered, d => Assert.Equal(1, d.Value));
    }

    [Fact]
    public async Task Callers_that_cancel_while_the_server_stalls_are_released_at_once_and_nothing_is_recorded()
    {
        await using var server = FakeMailServer.Start(MailServerMode.Stall);
        var (backend, ledger) = Backend(server);
        var burst = LoadProfile.Tenfold(LoadProfile.IntendedMailBurst);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var sends = Enumerable.Range(0, burst).Select(n => Task.Run(async () =>
        {
            try
            {
                await backend.SendAsync(Mail(n), cts.Token);
                return false;
            }
            catch (OperationCanceledException)
            {
                return true;
            }
        }, Ct)).ToArray();
        Assert.True(await Probe.UntilAsync(() => server.OpenNow == burst, TimeSpan.FromSeconds(10), Ct), $"only {server.OpenNow} of {burst} sends reached the server");

        var cancelled = Stopwatch.StartNew();
        await cts.CancelAsync();
        var outcomes = await Task.WhenAll(sends).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        TestContext.Current.SendDiagnosticMessage($"{burst} stalled sends released {cancelled.ElapsedMilliseconds} ms after cancel");
        Assert.All(outcomes, released => Assert.True(released));
        Assert.True(cancelled.Elapsed < TimeSpan.FromSeconds(5), $"release took {cancelled.ElapsedMilliseconds} ms");
        Assert.All(Enumerable.Range(0, burst), n => Assert.Null(ledger.Find($"load-key-{n}")));
        Assert.True(await Probe.UntilAsync(() => server.OpenNow == 0, TimeSpan.FromSeconds(5), Ct), $"{server.OpenNow} connections were left open after cancel");
    }

    [Fact]
    public async Task The_health_probe_reports_a_dropping_server_as_unreachable_without_hanging()
    {
        await using var server = FakeMailServer.Start(MailServerMode.DropOnAccept);
        var (backend, _) = Backend(server);
        var watch = Stopwatch.StartNew();

        var health = await backend.ProbeAsync(Ct);

        Assert.False(health.Reachable);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"probe took {watch.Elapsed.TotalSeconds:F1} s");
    }

    // Known defect (verified: the send ran 120 s). ImapSmtpBackend sets no client timeout, so without a caller token a stalled
    // server holds a send for MailKit's default. Explicit: run with `-explicit only`; drop Explicit when the back end bounds its own calls.
    [Fact(Explicit = true)]
    [Trait("Category", "KnownDefect")]
    public async Task A_send_gives_up_by_itself_when_the_server_stalls()
    {
        await using var server = FakeMailServer.Start(MailServerMode.Stall);
        var (backend, ledger) = Backend(server);
        var watch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<Exception>(() => backend.SendAsync(Mail(1), CancellationToken.None));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"the send gave up after {watch.Elapsed.TotalSeconds:F0} s");
        Assert.Null(ledger.Find("load-key-1"));
    }

    // Known defect (verified: the server received the message more than once). The in-memory SendLedger checks, then records, so
    // overlapping sends of one key can all reach the server. The durable mail_outbound ledger (doc 22) must close this.
    [Fact(Explicit = true)]
    [Trait("Category", "KnownDefect")]
    public async Task Overlapping_sends_of_one_key_reach_the_server_once()
    {
        await using var server = FakeMailServer.Start(MailServerMode.Healthy);
        var (backend, _) = Backend(server);

        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(() => backend.SendAsync(Mail(1, "same-key"), Ct), Ct)));

        Assert.Equal(1, server.Delivered.Values.Sum());
    }

    [Fact]
    [Trait("Category", "Soak")]
    public async Task Soak_a_server_that_flaps_between_healthy_and_broken_never_loses_or_repeats_a_message()
    {
        LoadProfile.RequireSoak();
        await using var server = FakeMailServer.Start(MailServerMode.Healthy);
        var (backend, ledger) = Backend(server);
        var memory = MemoryWatch.Start();
        var clock = Stopwatch.StartNew();
        var modes = new[] { MailServerMode.Healthy, MailServerMode.DropAfterGreeting, MailServerMode.Healthy, MailServerMode.DropMidData, MailServerMode.DropOnAccept };
        var n = 0;
        var round = 0;
        while (clock.Elapsed < TimeSpan.FromSeconds(LoadProfile.SoakSeconds))
        {
            server.Mode = modes[round++ % modes.Length];
            var batch = Enumerable.Range(n, LoadProfile.Tenfold(LoadProfile.IntendedMailBurst)).ToArray();
            n += batch.Length;
            await Task.WhenAll(batch.Select(i => Task.Run(async () =>
            {
                try
                {
                    await backend.SendAsync(Mail(i), Ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Expected while the server is broken; the final healthy pass resends.
                }
            }, Ct)));
            await Task.Delay(500, Ct); // one burst of 10x the intended 20 every half second, not a tight loop
        }

        server.Mode = MailServerMode.Healthy;
        // The retry pass resends in chunks of one burst: a retry storm of thousands of sockets at once is its own failure.
        foreach (var chunk in Enumerable.Range(0, n).Where(i => ledger.Find($"load-key-{i}") is null).Chunk(LoadProfile.Tenfold(LoadProfile.IntendedMailBurst)))
            await Task.WhenAll(chunk.Select(i => Task.Run(() => backend.SendAsync(Mail(i), Ct), Ct)));

        Assert.Equal(n, server.Delivered.Count);
        Assert.All(server.Delivered, d => Assert.Equal(1, d.Value));
        Assert.True(memory.GrowthMib() < _memoryBoundMib, $"managed memory grew {memory.GrowthMib():F1} MiB over {LoadProfile.SoakSeconds}s");
    }
}
