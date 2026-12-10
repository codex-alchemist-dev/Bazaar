using Bazaar.RyuseiFuda.PrDone;
using Bazaar.Server.Git;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.RyuseiFuda.PrDone.Tests;

public sealed class PrDoneObserverTests
{
    private static readonly DateTimeOffset _at = DateTimeOffset.UnixEpoch.AddDays(1);

    private sealed class RecordingMover : IMergedPrCardMover
    {
        public List<string> Refs { get; } = [];

        public Task<int> MoveAsync(string prRef, CancellationToken cancellationToken)
        {
            Refs.Add(prRef);
            return Task.FromResult(1);
        }
    }

    [Fact]
    public async Task A_merged_github_pr_moves_the_card_linked_to_owner_repo_number()
    {
        var mover = new RecordingMover();

        await new PrDoneForgeFactObserver(mover).OnPrFactAsync(new PrMerged("github", "acme/widgets", 42, _at, "t", "bot", _at), TestContext.Current.CancellationToken);

        Assert.Equal(["acme/widgets#42"], mover.Refs);
    }

    [Fact]
    public async Task A_revert_fact_moves_nothing()
    {
        var mover = new RecordingMover();

        await new PrDoneForgeFactObserver(mover).OnPrFactAsync(new PrReverted("github", "acme/widgets", 42, _at, 43, _at), TestContext.Current.CancellationToken);

        Assert.Empty(mover.Refs);
    }

    [Fact]
    public async Task A_merge_on_another_provider_moves_nothing_because_the_pr_link_has_no_provider_part()
    {
        var mover = new RecordingMover();

        await new PrDoneForgeFactObserver(mover).OnPrFactAsync(new PrMerged("gitlab", "group/sub/proj", 5, _at, "t", "bot", _at), TestContext.Current.CancellationToken);

        Assert.Empty(mover.Refs);
    }

    [Fact]
    public void The_component_registers_one_observer_and_a_replacement_mover_wins()
    {
        var services = new ServiceCollection();
        var custom = new RecordingMover();
        services.AddSingleton<IMergedPrCardMover>(custom);

        services.AddBazaarPrDone();
        services.AddBazaarPrDone();

        using var provider = services.BuildServiceProvider();
        var observer = Assert.Single(provider.GetServices<IForgePrFactObserver>());
        Assert.IsType<PrDoneForgeFactObserver>(observer);
        Assert.Same(custom, provider.GetRequiredService<IMergedPrCardMover>());
    }
}
