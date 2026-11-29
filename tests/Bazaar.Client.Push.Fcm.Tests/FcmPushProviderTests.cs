using Bazaar.Client.Push.Fcm;

namespace Bazaar.Client.Push.Fcm.Tests;

/// <summary>An in-memory FCM token source that returns a scripted token and records each call.</summary>
internal sealed class FakeFcmTokenSource : IFcmTokenSource
{
    private readonly string? _token;

    public FakeFcmTokenSource(string? token) => _token = token;

    public int Calls { get; private set; }

    public Task<string> GetRegistrationTokenAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Calls++;
        return Task.FromResult(_token!);
    }
}

/// <summary>The FCM push provider: the registration token is returned as the wake-up address.</summary>
public sealed class FcmPushProviderTests
{
    [Fact]
    public void Name_is_fcm()
    {
        var provider = new FcmPushProvider(new FakeFcmTokenSource("token"));

        Assert.Equal("fcm", provider.Name);
    }

    [Fact]
    public async Task Registration_returns_the_token_from_the_source()
    {
        var source = new FakeFcmTokenSource("fake-fcm-registration-token");
        var provider = new FcmPushProvider(source);

        var token = await provider.RegisterAsync(TestContext.Current.CancellationToken);

        Assert.Equal("fake-fcm-registration-token", token);
        Assert.Equal(1, source.Calls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Missing_token_is_an_error(string? token)
    {
        var provider = new FcmPushProvider(new FakeFcmTokenSource(token));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.RegisterAsync(TestContext.Current.CancellationToken));

        Assert.Equal("FCM returned no registration token.", error.Message);
    }

    [Fact]
    public void Null_token_source_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => new FcmPushProvider(null!));
    }
}
