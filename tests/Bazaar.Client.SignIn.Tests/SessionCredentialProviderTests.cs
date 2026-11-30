namespace Bazaar.Client.SignIn.Tests;

public sealed class SessionCredentialProviderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task Signed_out_there_is_no_token()
    {
        var provider = new SessionCredentialProvider(new InMemorySessionStore(), new FixedTime(_now));
        await provider.InitializeAsync(Ct);
        Assert.Null(provider.Current);
    }

    [Fact]
    public async Task A_saved_session_is_sent_from_the_first_request()
    {
        var store = new InMemorySessionStore();
        await store.SaveAsync(new ClientSession("access-1", "refresh-1", _now.AddMinutes(10)), Ct);
        var provider = new SessionCredentialProvider(store, new FixedTime(_now));
        await provider.InitializeAsync(Ct);
        Assert.Equal("access-1", provider.Current);
    }

    [Fact]
    public async Task Signing_in_and_out_changes_the_token_at_once()
    {
        var provider = new SessionCredentialProvider(new InMemorySessionStore(), new FixedTime(_now));
        await provider.SaveAsync(new ClientSession("access-2", "refresh-2", _now.AddMinutes(10)), Ct);
        Assert.Equal("access-2", provider.Current);
        await provider.ClearAsync(Ct);
        Assert.Null(provider.Current);
    }

    [Fact]
    public async Task A_token_near_expiry_starts_one_refresh_and_the_new_token_replaces_it()
    {
        var time = new FixedTime(_now);
        var provider = new SessionCredentialProvider(new InMemorySessionStore(), time);
        await provider.SaveAsync(new ClientSession("old", "refresh", _now.AddSeconds(30)), Ct);
        var calls = 0;
        var done = new TaskCompletionSource();
        provider.AttachRefresh(async token =>
        {
            Interlocked.Increment(ref calls);
            await provider.SaveAsync(new ClientSession("new", "refresh-new", _now.AddMinutes(10)), Ct);
            done.TrySetResult();
            return new SignInResult(SignInOutcome.SignedIn, "Signed in.");
        });

        Assert.Equal("old", provider.Current);
        _ = provider.Current;
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal("new", provider.Current);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task A_fresh_token_never_refreshes()
    {
        var provider = new SessionCredentialProvider(new InMemorySessionStore(), new FixedTime(_now));
        await provider.SaveAsync(new ClientSession("fresh", "refresh", _now.AddMinutes(10)), Ct);
        var calls = 0;
        provider.AttachRefresh(_ =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(new SignInResult(SignInOutcome.Refused, "no"));
        });
        _ = provider.Current;
        await Task.Delay(50, Ct);
        Assert.Equal(0, calls);
    }
}
