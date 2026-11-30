using Cdax.Core;

namespace Bazaar.Server.ExportFramework.Postgres.Tests;

/// <summary>A store under test and whatever backs it. Disposing the handle drops the backing state.</summary>
public sealed class RunStoreHandle(IExportRunStore store, Func<ValueTask> dispose) : IAsyncDisposable
{
    public IExportRunStore Store { get; } = store;

    public ValueTask DisposeAsync() => dispose();
}

/// <summary>
/// The behaviour every <see cref="IExportRunStore"/> must show (doc 76 section 5.4). The process-local store and the Postgres store both
/// run these tests, so the two cannot drift apart. A derived class supplies a fresh store per test.
/// </summary>
public abstract class ExportRunStoreContract
{
    internal static readonly DateTimeOffset T0 = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);
    internal static readonly Principal Owner = Principal.User("owner");
    internal static readonly Principal Charles = Principal.Agent("charles");

    protected abstract Task<RunStoreHandle> OpenAsync(CancellationToken ct);

    internal static ExportRunRecord Run(
        Guid? id = null,
        Principal? requester = null,
        ExportRunState state = ExportRunState.Complete,
        DateTimeOffset? started = null,
        DateTimeOffset? finished = null,
        IReadOnlyList<ExportFileRef>? files = null,
        string? scopeId = null,
        Guid? token = null,
        string? error = null) =>
        new(
            id ?? Guid.NewGuid(),
            "jsonl.v1",
            "1",
            requester ?? Owner,
            "instance",
            scopeId,
            state,
            files ?? [],
            token,
            started ?? T0,
            finished,
            error);

    [Fact]
    public async Task A_saved_run_reads_back_unchanged()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await OpenAsync(ct);
        var files = new[]
        {
            new ExportFileRef("data/messages.jsonl", "application/jsonl", 1234, new string('a', 64)),
            new ExportFileRef("manifest.json", "application/json", 56, new string('b', 64)),
        };
        var run = Run(requester: Charles, files: files, scopeId: "gc-7", token: Guid.NewGuid(), finished: T0.AddMinutes(2));

        await handle.Store.SaveAsync(run, ct);
        var read = await handle.Store.GetAsync(run.RunId, ct);

        Assert.NotNull(read);
        Assert.Equal(run.ProviderId, read.ProviderId);
        Assert.Equal(run.FormatVersion, read.FormatVersion);
        Assert.Equal(Charles, read.Requester);
        Assert.Equal("instance", read.ScopeKind);
        Assert.Equal("gc-7", read.ScopeId);
        Assert.Equal(ExportRunState.Complete, read.State);
        Assert.Equal(run.TokenId, read.TokenId);
        Assert.Equal(T0, read.StartedAt);
        Assert.Equal(T0.AddMinutes(2), read.FinishedAt);
        Assert.Equal(files, read.Files);
    }

    [Fact]
    public async Task An_unknown_run_reads_as_null()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await OpenAsync(ct);

        Assert.Null(await handle.Store.GetAsync(Guid.NewGuid(), ct));
    }

    [Fact]
    public async Task Saving_the_same_run_id_again_replaces_the_record()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await OpenAsync(ct);
        var id = Guid.NewGuid();
        await handle.Store.SaveAsync(Run(id, state: ExportRunState.Running), ct);

        await handle.Store.SaveAsync(Run(id, state: ExportRunState.Failed, finished: T0.AddSeconds(5), error: "provider_failed"), ct);
        var read = await handle.Store.GetAsync(id, ct);

        Assert.NotNull(read);
        Assert.Equal(ExportRunState.Failed, read.State);
        Assert.Equal("provider_failed", read.ErrorCode);
        Assert.Equal(T0.AddSeconds(5), read.FinishedAt);
        Assert.Single(await handle.Store.ListByRequesterAsync(Owner, 10, ct));
    }

    [Theory]
    [InlineData(ExportRunState.Queued)]
    [InlineData(ExportRunState.Running)]
    [InlineData(ExportRunState.Complete)]
    [InlineData(ExportRunState.Failed)]
    [InlineData(ExportRunState.Incomplete)]
    public async Task Every_run_state_round_trips(ExportRunState state)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await OpenAsync(ct);
        var run = Run(state: state);

        await handle.Store.SaveAsync(run, ct);

        Assert.Equal(state, (await handle.Store.GetAsync(run.RunId, ct))!.State);
    }

    [Fact]
    public async Task The_list_by_requester_is_newest_first_limited_and_never_shows_another_principal()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await OpenAsync(ct);
        var oldest = Run(started: T0);
        var newest = Run(started: T0.AddHours(2));
        var middle = Run(started: T0.AddHours(1));
        var other = Run(requester: Charles, started: T0.AddHours(3));
        foreach (var run in new[] { oldest, newest, other, middle })
        {
            await handle.Store.SaveAsync(run, ct);
        }

        var all = await handle.Store.ListByRequesterAsync(Owner, 10, ct);
        var two = await handle.Store.ListByRequesterAsync(Owner, 2, ct);

        Assert.Equal([newest.RunId, middle.RunId, oldest.RunId], all.Select(r => r.RunId));
        Assert.Equal([newest.RunId, middle.RunId], two.Select(r => r.RunId));
        Assert.All(all, r => Assert.Equal(Owner, r.Requester));
        Assert.Equal(other.RunId, Assert.Single(await handle.Store.ListByRequesterAsync(Charles, 10, ct)).RunId);
    }

    [Fact]
    public async Task A_zero_or_negative_limit_lists_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await OpenAsync(ct);
        await handle.Store.SaveAsync(Run(), ct);

        Assert.Empty(await handle.Store.ListByRequesterAsync(Owner, 0, ct));
        Assert.Empty(await handle.Store.ListByRequesterAsync(Owner, -3, ct));
    }

    [Fact]
    public async Task The_finished_before_list_holds_only_complete_runs_before_the_cutoff_oldest_first()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await OpenAsync(ct);
        var early = Run(finished: T0.AddHours(1));
        var late = Run(finished: T0.AddHours(3));
        var tooNew = Run(finished: T0.AddHours(10));
        var failed = Run(state: ExportRunState.Failed, finished: T0.AddHours(1), error: "x");
        var running = Run(state: ExportRunState.Running);
        foreach (var run in new[] { late, tooNew, failed, running, early })
        {
            await handle.Store.SaveAsync(run, ct);
        }

        var expired = await handle.Store.ListFinishedBeforeAsync(T0.AddHours(5), ct);

        Assert.Equal([early.RunId, late.RunId], expired.Select(r => r.RunId));
    }

    [Fact]
    public async Task A_run_is_history_so_a_save_of_another_run_never_removes_one()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await OpenAsync(ct);
        var first = Run();
        var second = Run();

        await handle.Store.SaveAsync(first, ct);
        await handle.Store.SaveAsync(second, ct);

        Assert.NotNull(await handle.Store.GetAsync(first.RunId, ct));
        Assert.NotNull(await handle.Store.GetAsync(second.RunId, ct));
    }
}
