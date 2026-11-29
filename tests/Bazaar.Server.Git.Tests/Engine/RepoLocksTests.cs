namespace Bazaar.Server.Git.Tests.Engine;

public class RepoLocksTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Two_acquires_on_one_key_serialise()
    {
        var locks = new RepoLocks(TimeSpan.FromSeconds(10));
        var first = await locks.AcquireAsync("repo-a", Ct);

        var second = locks.AcquireAsync("repo-a", Ct);
        await Task.Delay(100, Ct);
        Assert.False(second.IsCompleted);

        first.Dispose();
        using var lease = await second;
    }

    [Fact]
    public async Task Different_keys_run_in_parallel()
    {
        var locks = new RepoLocks(TimeSpan.FromSeconds(10));
        using var a = await locks.AcquireAsync("repo-a", Ct);
        using var b = await locks.AcquireAsync("repo-b", Ct);
        Assert.NotNull(b);
    }

    [Fact]
    public async Task Timeout_throws_and_the_holder_keeps_the_lock()
    {
        var locks = new RepoLocks(TimeSpan.FromMilliseconds(100));
        using var held = await locks.AcquireAsync("repo-a", Ct);

        await Assert.ThrowsAsync<GitLockTimeoutException>(() => locks.AcquireAsync("repo-a", Ct));
    }

    [Fact]
    public async Task Cancelled_wait_does_not_leak_the_lock()
    {
        var locks = new RepoLocks(TimeSpan.FromSeconds(10));
        var held = await locks.AcquireAsync("repo-a", Ct);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var waiting = locks.AcquireAsync("repo-a", cts.Token);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        held.Dispose();
        using var again = await locks.AcquireAsync("repo-a", Ct);
        Assert.NotNull(again);
    }

    [Fact]
    public async Task Already_cancelled_token_takes_nothing()
    {
        var locks = new RepoLocks(TimeSpan.FromSeconds(10));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => locks.AcquireAsync("repo-a", cts.Token));

        using var lease = await locks.AcquireAsync("repo-a", Ct);
        Assert.NotNull(lease);
    }

    [Fact]
    public async Task Double_dispose_releases_once()
    {
        var locks = new RepoLocks(TimeSpan.FromMilliseconds(100));
        var first = await locks.AcquireAsync("repo-a", Ct);
        first.Dispose();
        first.Dispose();

        using var second = await locks.AcquireAsync("repo-a", Ct);
        await Assert.ThrowsAsync<GitLockTimeoutException>(() => locks.AcquireAsync("repo-a", Ct));
    }

    [Fact]
    public async Task Merge_lane_is_independent_of_the_repo_lock_and_single_per_repo()
    {
        var locks = new RepoLocks(TimeSpan.FromMilliseconds(100));
        using var repoLock = await locks.AcquireAsync("repo-a", Ct);
        using var lane = await locks.AcquireMergeLaneAsync("repo-a", Ct);
        await Assert.ThrowsAsync<GitLockTimeoutException>(() => locks.AcquireMergeLaneAsync("repo-a", Ct));

        using var otherLane = await locks.AcquireMergeLaneAsync("repo-b", Ct);
        Assert.NotNull(otherLane);
    }
}
