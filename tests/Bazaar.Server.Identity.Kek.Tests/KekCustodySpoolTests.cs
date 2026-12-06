using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.Identity.Kek.Tests;

public sealed class KekCustodySpoolTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kek-spool-" + Guid.NewGuid().ToString("N"));

    private string SpoolPath => Path.Combine(_dir, "keys", "kek-custody-spool.jsonl");

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static KekCustodyAuditEvent Event(string kind) => new(DateTimeOffset.UnixEpoch, kind, "libsecret", "detail " + kind);

    [Fact]
    public async Task Events_are_on_disk_before_the_append_returns_and_no_database_is_needed()
    {
        var spool = new KekCustodySpool(SpoolPath);
        await new SpoolingKekCustodyAuditSink(spool).RecordAsync(Event("kek.keyring.fallback"), TestContext.Current.CancellationToken);

        Assert.Contains("kek.keyring.fallback", await File.ReadAllTextAsync(SpoolPath, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_write_fails_the_record_so_the_open_fails()
    {
        Directory.CreateDirectory(_dir);
        var blocker = Path.Combine(_dir, "blocker");
        await File.WriteAllTextAsync(blocker, "x", TestContext.Current.CancellationToken);
        var spool = new KekCustodySpool(Path.Combine(blocker, "keys", "spool.jsonl"));

        await Assert.ThrowsAnyAsync<IOException>(async () => await spool.AppendAsync(Event("a"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Flush_writes_in_order_with_the_spool_id_and_removes_the_file()
    {
        var spool = new KekCustodySpool(SpoolPath);
        await spool.AppendAsync(Event("one"), TestContext.Current.CancellationToken);
        await spool.AppendAsync(Event("two"), TestContext.Current.CancellationToken);
        var log = new ListLog();

        Assert.Equal(2, await spool.FlushAsync(log, TestContext.Current.CancellationToken));

        Assert.Equal(["one", "two"], log.Entries.Select(e => e.Kind));
        Assert.All(log.Entries, e => Assert.Contains("spoolId", e.Payload, StringComparison.Ordinal));
        Assert.False(File.Exists(SpoolPath));
    }

    [Fact]
    public async Task A_failed_audit_write_keeps_the_unwritten_lines_for_the_next_pass()
    {
        var spool = new KekCustodySpool(SpoolPath);
        await spool.AppendAsync(Event("one"), TestContext.Current.CancellationToken);
        await spool.AppendAsync(Event("two"), TestContext.Current.CancellationToken);
        var log = new ListLog { FailOnSecond = true };

        await Assert.ThrowsAsync<InvalidOperationException>(() => spool.FlushAsync(log, TestContext.Current.CancellationToken));
        log.FailOnSecond = false;
        Assert.Equal(1, await spool.FlushAsync(log, TestContext.Current.CancellationToken));

        Assert.Equal(["one", "two"], log.Entries.Select(e => e.Kind));
    }

    private sealed class ListLog : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public bool FailOnSecond { get; set; }

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            if (FailOnSecond && Entries.Count == 1)
            {
                throw new InvalidOperationException("database down");
            }

            Entries.Add(e);
            return Task.CompletedTask;
        }
    }
}
