using Bazaar.Erasure.Abstractions;

namespace Bazaar.Erasure.Tests;

/// <summary>Doc 01 C01: "Erasure destroys the key and appends a system tombstone." The tombstone follows key destruction and never precedes it.</summary>
public sealed class ErasureTombstoneTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid _person = Guid.NewGuid();

    private sealed class FakeKeys(PersonKeyEraseResult? result = null, bool throws = false) : IPersonKeyEraser
    {
        public Task<PersonKeyEraseResult> EraseAsync(Guid personId, CancellationToken ct = default) =>
            throws ? throw new InvalidOperationException("boom") : Task.FromResult(result ?? new PersonKeyEraseResult(1, 0));
    }

    private sealed class FakeHolds(bool held = false) : ILegalHoldReader
    {
        public Task<bool> IsPersonHeldAsync(Guid personId, CancellationToken ct = default) => Task.FromResult(held);
    }

    private sealed class FakeTombstones(bool throws = false) : IErasureTombstoneWriter
    {
        public List<Guid> Calls { get; } = [];

        public Task<ErasureTombstoneResult> AppendAsync(Guid personId, CancellationToken ct = default)
        {
            Calls.Add(personId);
            return throws ? throw new InvalidOperationException("log down") : Task.FromResult(new ErasureTombstoneResult(3, 1));
        }
    }

    private static ErasureCoordinator Make(FakeKeys keys, FakeTombstones? tombstones, bool held = false) =>
        new(keys, new FakeHolds(held), [], tombstones);

    [Fact]
    public async Task A_destroyed_key_is_followed_by_the_tombstone()
    {
        var tombstones = new FakeTombstones();

        var report = await Make(new FakeKeys(), tombstones).EraseAsync(_person, Ct);

        Assert.Equal(_person, Assert.Single(tombstones.Calls));
        Assert.Equal(new ErasureTombstoneResult(3, 1), report.Tombstones);
        Assert.True(report.IsComplete);
    }

    [Fact]
    public async Task A_repeat_run_after_the_key_is_gone_runs_the_idempotent_tombstone_again()
    {
        var tombstones = new FakeTombstones();

        var report = await Make(new FakeKeys(new PersonKeyEraseResult(0, 1)), tombstones).EraseAsync(_person, Ct);

        Assert.Equal(PersonKeyOutcome.AlreadyDestroyed, report.KeyOutcome);
        Assert.Single(tombstones.Calls);
    }

    [Theory]
    [InlineData(0, 0)]
    public async Task No_key_on_file_means_no_tombstone(int destroyed, int already)
    {
        var tombstones = new FakeTombstones();

        var report = await Make(new FakeKeys(new PersonKeyEraseResult(destroyed, already)), tombstones).EraseAsync(_person, Ct);

        Assert.Empty(tombstones.Calls);
        Assert.Null(report.Tombstones);
    }

    [Fact]
    public async Task A_failed_key_destruction_appends_no_tombstone()
    {
        var tombstones = new FakeTombstones();

        var report = await Make(new FakeKeys(throws: true), tombstones).EraseAsync(_person, Ct);

        Assert.Equal(PersonKeyOutcome.Failed, report.KeyOutcome);
        Assert.Empty(tombstones.Calls);
    }

    [Fact]
    public async Task A_legal_hold_appends_no_tombstone()
    {
        var tombstones = new FakeTombstones();

        var report = await Make(new FakeKeys(), tombstones, held: true).EraseAsync(_person, Ct);

        Assert.Equal(PersonKeyOutcome.HeldQueued, report.KeyOutcome);
        Assert.Empty(tombstones.Calls);
    }

    [Fact]
    public async Task A_failing_tombstone_is_recorded_and_makes_the_erasure_incomplete()
    {
        var report = await Make(new FakeKeys(), new FakeTombstones(throws: true)).EraseAsync(_person, Ct);

        Assert.Equal(PersonKeyOutcome.Destroyed, report.KeyOutcome);
        Assert.Equal(nameof(InvalidOperationException), report.TombstoneError);
        Assert.False(report.IsComplete);
        Assert.Contains(report.Failures, f => f.StartsWith("tombstone failed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_a_registered_tombstone_writer_the_run_still_reports_the_key()
    {
        var report = await Make(new FakeKeys(), tombstones: null).EraseAsync(_person, Ct);

        Assert.True(report.KeyDestroyed);
        Assert.Null(report.Tombstones);
    }
}
