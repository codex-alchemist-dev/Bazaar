using Bazaar.Components.ManagedPostgres.Secrets;

namespace Bazaar.Components.ManagedPostgres.Tests;

public sealed class ManagedPasswordStoresTests
{
    [Fact]
    public void The_highest_priority_wins_whatever_the_registration_order()
    {
        var low = new Store(0);
        var high = new Store(100);

        Assert.Same(high, ManagedPasswordStores.Pick([low, high]));
        Assert.Same(high, ManagedPasswordStores.Pick([high, low]));
    }

    [Fact]
    public void A_tie_goes_to_the_first_registered_and_an_unusable_store_is_skipped()
    {
        var first = new Store(0);
        var second = new Store(0);

        Assert.Same(first, ManagedPasswordStores.Pick([first, second]));
        Assert.Same(second, ManagedPasswordStores.Pick([new Store(-1), second]));
        Assert.Null(ManagedPasswordStores.Pick([new Store(-1)]));
        Assert.Null(ManagedPasswordStores.Pick([]));
    }

    private sealed class Store(int priority) : IManagedPasswordStore
    {
        public int Priority => priority;

        public Task<string?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task SaveAsync(string password, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

public sealed class SelectedManagedPasswordStoreTests
{
    [Fact]
    public async Task The_choice_is_made_on_each_call_so_a_store_that_becomes_usable_later_wins()
    {
        var late = new Store(-1);
        var always = new Store(0);
        var selected = new SelectedManagedPasswordStore([always, late]);

        await selected.SaveAsync("one", TestContext.Current.CancellationToken);
        late.Priority = 100;
        await selected.SaveAsync("two", TestContext.Current.CancellationToken);

        Assert.Equal(["one"], always.Saved);
        Assert.Equal(["two"], late.Saved);
    }

    [Fact]
    public async Task With_no_usable_store_it_fails_loudly()
    {
        var selected = new SelectedManagedPasswordStore([new Store(-1)]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => selected.LoadAsync(TestContext.Current.CancellationToken));
    }

    private sealed class Store(int priority) : IManagedPasswordStore
    {
        public int Priority { get; set; } = priority;

        public List<string> Saved { get; } = [];

        public Task<string?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task SaveAsync(string password, CancellationToken cancellationToken)
        {
            Saved.Add(password);
            return Task.CompletedTask;
        }
    }
}
