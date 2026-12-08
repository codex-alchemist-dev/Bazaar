using Cdax.Kodo.Sentinel;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Kodo.Sentinel.Tests;

public sealed class SentinelCommandWatcherTests : IDisposable
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private readonly TempDirectory _dir = new();

    private sealed class Stopper(bool running = true) : IKodoStopper
    {
        public int Stops { get; private set; }

        public bool StopCurrent()
        {
            Stops++;
            return running;
        }
    }

    private sealed class Journal : ISentinelJournal
    {
        public List<SentinelJournalEvent> Events { get; } = [];

        public void Append(SentinelJournalEvent sentinelEvent) => Events.Add(sentinelEvent);
    }

    public void Dispose() => _dir.Dispose();

    private string Folder => _dir.Combine(SentinelCommandWatcher.FolderName);

    private void Drop(string content, string? name = null)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, name ?? Guid.NewGuid().ToString("N") + ".json"), content);
    }

    private SentinelCommandWatcher Watcher(Stopper stopper, Journal journal, PromotionOutcome rollback = PromotionOutcome.RolledBack, Action? onRollback = null) =>
        new(_dir.Path, _ =>
        {
            onRollback?.Invoke();
            return Task.FromResult(rollback);
        }, stopper, journal, new FakeTimeProvider(), NullLogger<SentinelCommandWatcher>.Instance);

    [Fact]
    public async Task Restart_stops_the_child_journals_it_and_deletes_the_file()
    {
        var stopper = new Stopper();
        var journal = new Journal();
        Drop("""{"control":"restart","idempotencyKey":"k"}""");

        await Watcher(stopper, journal).ProcessPendingAsync(_ct);

        Assert.Equal(1, stopper.Stops);
        Assert.Equal("restart_requested", Assert.Single(journal.Events).Cause);
        Assert.Empty(Directory.GetFiles(Folder));
    }

    [Fact]
    public async Task Rollback_stops_the_child_only_when_the_switch_happened()
    {
        var done = new Stopper();
        var doneJournal = new Journal();
        Drop("""{"control":"rollback"}""");
        await Watcher(done, doneJournal).ProcessPendingAsync(_ct);

        var refused = new Stopper();
        var refusedJournal = new Journal();
        Drop("""{"control":"rollback"}""");
        await Watcher(refused, refusedJournal, PromotionOutcome.Rejected).ProcessPendingAsync(_ct);

        Assert.Equal(1, done.Stops);
        Assert.Equal(SentinelCauses.OperatorRollback, Assert.Single(doneJournal.Events).Cause);
        Assert.Equal(0, refused.Stops);
        Assert.Equal("rollback_rejected", Assert.Single(refusedJournal.Events).Cause);
    }

    [Theory]
    [InlineData("""{"control":"format-disk"}""", null)]
    [InlineData("not json", null)]
    [InlineData("""{"control":"restart"}""", "evil.json")]
    [InlineData("""{"control":"restart"}""", "../../escape.json")]
    public async Task Anything_unexpected_is_rejected_and_runs_nothing(string content, string? name)
    {
        var stopper = new Stopper();
        var journal = new Journal();
        Directory.CreateDirectory(Folder);
        string file = Path.GetFileName(name ?? Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(Path.Combine(Folder, file), content);

        await Watcher(stopper, journal).ProcessPendingAsync(_ct);

        Assert.Equal(0, stopper.Stops);
        Assert.Equal("command_rejected", Assert.Single(journal.Events).Cause);
        Assert.Empty(Directory.GetFiles(Folder));
    }

    [Fact]
    public async Task An_oversized_file_is_rejected()
    {
        var stopper = new Stopper();
        var journal = new Journal();
        Drop("{\"control\":\"restart\",\"pad\":\"" + new string('x', 4096) + "\"}");

        await Watcher(stopper, journal).ProcessPendingAsync(_ct);

        Assert.Equal(0, stopper.Stops);
        Assert.Equal("command_rejected", Assert.Single(journal.Events).Cause);
    }

    [Fact]
    public async Task No_command_folder_is_a_quiet_pass()
    {
        var journal = new Journal();

        await Watcher(new Stopper(), journal).ProcessPendingAsync(_ct);

        Assert.Empty(journal.Events);
    }

    private SentinelCommandWatcher PromotingWatcher(Stopper stopper, Journal journal, PromotionOutcome outcome, List<byte[]> seen) =>
        new(_dir.Path, _ => Task.FromResult(PromotionOutcome.Rejected), stopper, journal, new FakeTimeProvider(), NullLogger<SentinelCommandWatcher>.Instance, (pointer, _) =>
        {
            seen.Add(pointer);
            return Task.FromResult(outcome);
        });

    [Fact]
    public async Task Promote_hands_the_pointer_to_the_switcher_and_restarts_kodo_when_it_is_promoted()
    {
        var stopper = new Stopper();
        var journal = new Journal();
        var seen = new List<byte[]>();
        Drop("""{"control":"promote","pointer":"AQID"}""");

        await PromotingWatcher(stopper, journal, PromotionOutcome.Promoted, seen).ProcessPendingAsync(_ct);

        Assert.Equal([1, 2, 3], Assert.Single(seen));
        Assert.Equal(1, stopper.Stops);
        Assert.Equal("promotion_promoted", Assert.Single(journal.Events).Cause);
    }

    [Fact]
    public async Task Promote_that_is_rejected_does_not_restart_kodo()
    {
        var stopper = new Stopper();
        var journal = new Journal();
        Drop("""{"control":"promote","pointer":"AQID"}""");

        await PromotingWatcher(stopper, journal, PromotionOutcome.Rejected, []).ProcessPendingAsync(_ct);

        Assert.Equal(0, stopper.Stops);
        Assert.Equal("promotion_rejected", Assert.Single(journal.Events).Cause);
    }

    private sealed class CountingHandoff : IKodoHandoff
    {
        public int Completed { get; private set; }

        public void CompleteHandoff() => Completed++;
    }

    [Theory]
    [InlineData(PromotionOutcome.Promoted)]
    [InlineData(PromotionOutcome.RolledBack)]
    [InlineData(PromotionOutcome.Rejected)]
    public async Task Every_promotion_outcome_ends_the_handoff_so_the_run_loop_can_start_a_slot(PromotionOutcome outcome)
    {
        var handoff = new CountingHandoff();
        var watcher = new SentinelCommandWatcher(
            _dir.Path, _ => Task.FromResult(PromotionOutcome.Rejected), new Stopper(), new Journal(), new FakeTimeProvider(),
            NullLogger<SentinelCommandWatcher>.Instance, (_, _) => Task.FromResult(outcome), handoff);
        Drop("""{"control":"promote","pointer":"AQID"}""");

        await watcher.ProcessPendingAsync(_ct);

        Assert.Equal(1, handoff.Completed);
    }

    [Fact]
    public async Task A_switcher_that_throws_still_ends_the_handoff()
    {
        var handoff = new CountingHandoff();
        var watcher = new SentinelCommandWatcher(
            _dir.Path, _ => Task.FromResult(PromotionOutcome.Rejected), new Stopper(), new Journal(), new FakeTimeProvider(),
            NullLogger<SentinelCommandWatcher>.Instance, (_, _) => throw new InvalidOperationException("boom"), handoff);
        Drop("""{"control":"promote","pointer":"AQID"}""");

        await Assert.ThrowsAsync<InvalidOperationException>(() => watcher.ProcessPendingAsync(_ct));

        Assert.Equal(1, handoff.Completed);
    }

    [Fact]
    public async Task Promote_without_a_valid_pointer_or_without_promotion_enabled_is_rejected()
    {
        var journal = new Journal();
        Drop("""{"control":"promote","pointer":"***"}""");
        await PromotingWatcher(new Stopper(), journal, PromotionOutcome.Promoted, []).ProcessPendingAsync(_ct);
        Drop("""{"control":"promote","pointer":"AQID"}""");
        await Watcher(new Stopper(), journal).ProcessPendingAsync(_ct);

        Assert.All(journal.Events, e => Assert.Equal("command_rejected", e.Cause));
        Assert.Equal(2, journal.Events.Count);
    }
}
