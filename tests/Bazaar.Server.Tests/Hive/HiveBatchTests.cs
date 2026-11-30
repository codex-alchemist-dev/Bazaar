using Bazaar.Server.Constellation.Memory.Notes;
using Bazaar.Server.Constellation.Memory.Trust;
using Bazaar.Server.Hive;
using Bazaar.Server.Hive.Abstractions;
using Bazaar.Server.Security.Taint;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Tests.Hive;

/// <summary>Candidate source stand-in: returns a fixed list and counts the runs that asked for it.</summary>
internal sealed class FakeHiveCandidateSource(IReadOnlyList<HiveCopyRequest> lessons) : IHiveCandidateSource
{
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public Task<IReadOnlyList<HiveCopyRequest>> ListNewEligibleAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref _calls);
        return Task.FromResult(lessons);
    }
}

public class HiveBatchTests
{
    private const string _origin = "project-atlas";
    private const string _target = "project-borealis";
    private static readonly DateTimeOffset _start = new(2026, 11, 1, 2, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Note(string title) =>
        NoteDocument.Create(
            new MemoryNote("01HZZZZZZZZZZZZZZZZZZZZZZZ", MemoryNoteTypes.TypeFor(MemoryKind.Procedural), title, _origin, MemoryKind.Procedural,
                MemoryNoteStatus.Active, 1, MemoryTier.AgentVerified, ContentTrust.Agent, false, null, [], [], null, []),
            "Retry with exponential backoff and jitter.\n").Serialize();

    /// <summary>One lesson from <see cref="_origin"/>, identified by its own note path.</summary>
    private static HiveCopyRequest Lesson(string title) =>
        new(new LessonRef(_origin, "projects/project-atlas/memory/lessons/" + title + ".md", HiveKind.Procedure), _target, Note(title),
            HiveSourceClass.Lesson, HiveSanitizerTerms.ForOrigin(_origin));

    private sealed class Rig
    {
        public Rig(int reviewDays = 30)
        {
            Options = new HiveCopyOptions { ReviewDays = reviewDays };
            Time = new FakeTimeProvider(_start);
            Grants = new InMemoryHiveGrantStore();
            Grants.AddAsync(new HiveGrant(_origin, _target, HiveKind.Procedure, "owner"), CancellationToken.None).GetAwaiter().GetResult();
            Ledger = new InMemoryHiveCopyLedger();
            Vault = new FakeHiveVault();
            Copies = new HiveCopyService(new HiveGrantPolicy(Grants, Options), Grants, Ledger, Vault, Vault, Options, Time);
        }

        public HiveCopyOptions Options { get; }

        public FakeTimeProvider Time { get; }

        public InMemoryHiveGrantStore Grants { get; }

        public InMemoryHiveCopyLedger Ledger { get; }

        public FakeHiveVault Vault { get; }

        public HiveCopyService Copies { get; }

        public HiveBatchRunner Runner(IHiveCandidateSource source) => new(Copies, source);
    }

    [Fact]
    public async Task Every_run_calls_the_release_sweep_and_releases_what_came_due()
    {
        var rig = new Rig(reviewDays: 30);
        var runner = rig.Runner(new FakeHiveCandidateSource([Lesson("first-lesson")]));

        var first = await runner.RunOnceAsync(Ct);
        Assert.Equal(1, first.Submitted);
        Assert.Equal(1, first.Held);
        Assert.Empty(first.Released);

        // Nothing is due yet, so the sweep runs and releases nothing.
        rig.Time.Advance(TimeSpan.FromDays(29));
        Assert.Empty((await runner.RunOnceAsync(Ct)).Released);
        Assert.Empty(rig.Vault.Files);

        // Once the window ends, the next run releases the copy under the grant.
        rig.Time.Advance(TimeSpan.FromDays(2));
        var third = await runner.RunOnceAsync(Ct);
        var released = Assert.Single(third.Released);
        Assert.Equal(HiveCopyStatus.Copied, released.Status);
        Assert.Contains("hive/procedure/first-lesson.md", rig.Vault.Files.Keys);
    }

    [Fact]
    public async Task Each_new_eligible_lesson_is_submitted_once_across_two_runs()
    {
        var rig = new Rig();
        var source = new FakeHiveCandidateSource([Lesson("alpha-lesson"), Lesson("beta-lesson")]);
        var runner = rig.Runner(source);

        var first = await runner.RunOnceAsync(Ct);
        var second = await runner.RunOnceAsync(Ct);

        Assert.Equal(2, first.Submitted);
        Assert.Equal(0, second.Submitted);
        Assert.Equal(2, source.Calls);
        Assert.Equal(2, (await rig.Ledger.ListPendingAsync(Ct)).Count);
        Assert.Empty(rig.Vault.Commits);
    }

    [Fact]
    public async Task A_refused_lesson_is_tried_again_on_the_next_run()
    {
        var rig = new Rig();
        await rig.Grants.RemoveAsync(_origin, _target, HiveKind.Procedure, Ct);
        var runner = rig.Runner(new FakeHiveCandidateSource([Lesson("gated-lesson")]));

        var first = await runner.RunOnceAsync(Ct);
        Assert.Equal(1, first.Submitted);
        Assert.Equal(0, first.Held);

        // A grant added later lets the same lesson through on the next night.
        await rig.Grants.AddAsync(new HiveGrant(_origin, _target, HiveKind.Procedure, "owner"), Ct);
        var second = await runner.RunOnceAsync(Ct);
        Assert.Equal(1, second.Held);
    }

    [Fact]
    public async Task An_overlapping_run_is_refused_while_the_first_one_is_in_progress()
    {
        var rig = new Rig();
        var entered = new SemaphoreSlim(0);
        var release = new SemaphoreSlim(0);
        var source = new BlockingCandidateSource(entered, release);
        var runner = rig.Runner(source);

        var first = runner.RunOnceAsync(Ct);
        await entered.WaitAsync(Ct);

        var overlapped = await runner.RunOnceAsync(Ct);
        Assert.True(overlapped.Skipped);
        Assert.Equal(0, overlapped.Submitted);

        release.Release();
        Assert.False((await first).Skipped);

        // The guard is released when the first run ends, so the next run goes ahead.
        source.Block = false;
        Assert.False((await runner.RunOnceAsync(Ct)).Skipped);
    }

    [Fact]
    public async Task An_empty_candidate_source_submits_nothing_and_writes_nothing()
    {
        var rig = new Rig();
        var result = await rig.Runner(new NoHiveCandidateSource()).RunOnceAsync(Ct);

        Assert.False(result.Skipped);
        Assert.Equal(0, result.Submitted);
        Assert.Equal(0, result.Held);
        Assert.Empty(result.Released);
        Assert.Empty(await rig.Ledger.ListPendingAsync(Ct));
        Assert.Empty(rig.Vault.Commits);
    }

    [Fact]
    public async Task The_shipped_source_returns_no_lessons()
    {
        Assert.Empty(await new NoHiveCandidateSource().ListNewEligibleAsync(Ct));
    }

    [Fact]
    public async Task The_service_runs_at_start_and_then_once_per_interval()
    {
        var rig = new Rig();
        var source = new FakeHiveCandidateSource([]);
        var runner = rig.Runner(source);
        var clock = new FakeTimeProvider(_start);
        using var service = new HiveBatchService(() => runner, HiveBatchOptions.Default, clock);

        await service.StartAsync(Ct);
        await WaitUntil(() => source.Calls >= 1);

        // Less than the interval passes: no second run.
        clock.Advance(TimeSpan.FromHours(23));
        await Task.Delay(100, Ct);
        Assert.Equal(1, source.Calls);

        // The interval ends: the job runs again. The loop advances in steps, in case the next delay is not yet registered.
        for (var i = 0; i < 200 && source.Calls < 2; i++)
        {
            clock.Advance(TimeSpan.FromHours(1));
            await Task.Delay(20, Ct);
        }

        Assert.True(source.Calls >= 2);
        await service.StopAsync(Ct);
    }

    [Fact]
    public void The_default_schedule_is_nightly()
    {
        Assert.Equal(TimeSpan.FromHours(24), HiveBatchOptions.Default.Interval);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }

    /// <summary>Holds the first run inside the candidate enumeration until the test releases it.</summary>
    private sealed class BlockingCandidateSource(SemaphoreSlim entered, SemaphoreSlim release) : IHiveCandidateSource
    {
        public bool Block { get; set; } = true;

        public async Task<IReadOnlyList<HiveCopyRequest>> ListNewEligibleAsync(CancellationToken ct)
        {
            if (Block)
            {
                entered.Release();
                await release.WaitAsync(ct);
            }

            return [];
        }
    }
}
