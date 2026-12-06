using Bazaar.Server.Vault.Writes;

namespace Bazaar.Server.Tests.Vault.Writes;

public sealed class CompositeVaultCommitObserverTests
{
    private sealed class Obs(Action? onCommit = null) : IVaultCommitObserver
    {
        public int Calls { get; private set; }

        public Task OnCommitAsync(string oldCommit, string newCommit, CancellationToken ct)
        {
            Calls++;
            onCommit?.Invoke();
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Every_observer_hears_the_commit()
    {
        var a = new Obs();
        var b = new Obs();
        await new CompositeVaultCommitObserver([a, b]).OnCommitAsync("o", "n", CancellationToken.None);

        Assert.Equal((1, 1), (a.Calls, b.Calls));
    }

    [Fact]
    public async Task One_failing_observer_does_not_blind_the_others_and_its_failure_is_rethrown()
    {
        var bad = new Obs(() => throw new InvalidOperationException("index down"));
        var good = new Obs();
        var composite = new CompositeVaultCommitObserver([bad, good]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => composite.OnCommitAsync("o", "n", CancellationToken.None));

        Assert.Equal(1, good.Calls);
    }

    [Fact]
    public async Task Several_failures_arrive_together()
    {
        var composite = new CompositeVaultCommitObserver(
            [new Obs(() => throw new InvalidOperationException("a")), new Obs(() => throw new InvalidOperationException("b"))]);

        var ex = await Assert.ThrowsAsync<AggregateException>(() => composite.OnCommitAsync("o", "n", CancellationToken.None));

        Assert.Equal(2, ex.InnerExceptions.Count);
    }

    [Fact]
    public void No_observer_is_empty() => Assert.True(new CompositeVaultCommitObserver([]).IsEmpty);
}
