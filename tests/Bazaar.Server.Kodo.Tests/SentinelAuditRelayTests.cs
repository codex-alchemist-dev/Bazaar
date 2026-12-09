using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Kodo.Tests;

public sealed class SentinelAuditRelayTests : IDisposable
{
    private sealed class Log : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public bool Fail { get; set; }

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            if (Fail)
            {
                throw new InvalidOperationException("down");
            }

            Entries.Add(e);
            return Task.CompletedTask;
        }
    }

    private readonly string _dir = Directory.CreateTempSubdirectory("kodo-relay-").FullName;
    private readonly Log _log = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private SentinelAuditRelay Relay(IAuditLog? log = null) =>
        new(new KodoServerOptions { DataDirectory = _dir }, log ?? _log, new FakeTimeProvider(), NullLogger<SentinelAuditRelay>.Instance);

    private string Journal => Path.Combine(_dir, SentinelAuditRelay.JournalFileName);

    private const string _rollback = "{\"at\":\"2026-11-30T05:00:00+00:00\",\"kind\":\"sentinel.rollback\",\"fromSlot\":\"slot-b\",\"toSlot\":\"slot-a\",\"cause\":\"probation_failed\",\"detail\":null}\n";

    [Fact]
    public async Task A_journal_line_becomes_one_audit_entry_with_the_sentinel_as_actor()
    {
        File.WriteAllText(Journal, _rollback);

        int relayed = await Relay().RelayOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, relayed);
        AuditEntry entry = Assert.Single(_log.Entries);
        Assert.Equal("kodo-sentinel", entry.Actor);
        Assert.Equal("kodo.sentinel.rollback", entry.Kind);
        Assert.Equal(DateTimeOffset.Parse("2026-11-30T05:00:00+00:00", System.Globalization.CultureInfo.InvariantCulture), entry.Ts);
        Assert.Contains("probation_failed", entry.Payload);
    }

    [Fact]
    public async Task A_second_pass_relays_nothing_old_and_picks_up_only_new_lines()
    {
        var ct = TestContext.Current.CancellationToken;
        File.WriteAllText(Journal, _rollback);
        await Relay().RelayOnceAsync(ct);

        Assert.Equal(0, await Relay().RelayOnceAsync(ct));
        File.AppendAllText(Journal, _rollback.Replace("rollback", "slot_switch", StringComparison.Ordinal));

        Assert.Equal(1, await Relay().RelayOnceAsync(ct));
        Assert.Equal(["kodo.sentinel.rollback", "kodo.sentinel.slot_switch"], _log.Entries.Select(e => e.Kind));
    }

    [Fact]
    public async Task A_line_still_being_written_waits_for_its_newline()
    {
        var ct = TestContext.Current.CancellationToken;
        File.WriteAllText(Journal, _rollback.TrimEnd('\n'));

        Assert.Equal(0, await Relay().RelayOnceAsync(ct));
        File.AppendAllText(Journal, "\n");

        Assert.Equal(1, await Relay().RelayOnceAsync(ct));
    }

    [Fact]
    public async Task A_failed_append_is_retried_and_nothing_is_lost()
    {
        var ct = TestContext.Current.CancellationToken;
        File.WriteAllText(Journal, _rollback);
        _log.Fail = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => Relay().RelayOnceAsync(ct));
        _log.Fail = false;

        Assert.Equal(1, await Relay().RelayOnceAsync(ct));
    }

    [Fact]
    public async Task A_malformed_line_is_skipped_and_the_next_line_still_relays()
    {
        File.WriteAllText(Journal, "not json\n" + _rollback);

        Assert.Equal(1, await Relay().RelayOnceAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_replaced_shorter_journal_starts_again_from_the_top()
    {
        var ct = TestContext.Current.CancellationToken;
        File.WriteAllText(Journal, _rollback + _rollback);
        await Relay().RelayOnceAsync(ct);
        File.WriteAllText(Journal, _rollback);

        Assert.Equal(1, await Relay().RelayOnceAsync(ct));
    }

    [Fact]
    public async Task With_no_audit_log_or_no_journal_it_relays_nothing()
    {
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(0, await Relay().RelayOnceAsync(ct));
        File.WriteAllText(Journal, _rollback);
        var noLog = new SentinelAuditRelay(new KodoServerOptions { DataDirectory = _dir }, null, new FakeTimeProvider(), NullLogger<SentinelAuditRelay>.Instance);

        Assert.Equal(0, await noLog.RelayOnceAsync(ct));
    }
}
