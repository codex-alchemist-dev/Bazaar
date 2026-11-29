using Bazaar.Client.Push.UnifiedPush;

namespace Bazaar.Client.Push.UnifiedPush.Tests;

/// <summary>An in-memory UnifiedPush distributor that returns a scripted endpoint and records each call.</summary>
internal sealed class FakeUnifiedPushDistributor : IUnifiedPushDistributor
{
    private readonly string? _endpoint;

    public FakeUnifiedPushDistributor(string? endpoint) => _endpoint = endpoint;

    public int Calls { get; private set; }

    public Task<string?> GetEndpointAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Calls++;
        return Task.FromResult(_endpoint);
    }
}

/// <summary>The UnifiedPush push provider: the distributor's endpoint is returned as the wake-up address.</summary>
public sealed class UnifiedPushPushProviderTests
{
    [Fact]
    public void Name_is_unifiedpush()
    {
        var provider = new UnifiedPushPushProvider(new FakeUnifiedPushDistributor("https://push.example.invalid/endpoint"));

        Assert.Equal("unifiedpush", provider.Name);
    }

    [Theory]
    [InlineData("https://push.example.invalid/fake-endpoint")]
    [InlineData("http://push.example.invalid/fake-endpoint")]
    public async Task Absolute_http_and_https_endpoints_are_returned_unchanged(string endpoint)
    {
        var distributor = new FakeUnifiedPushDistributor(endpoint);
        var provider = new UnifiedPushPushProvider(distributor);

        var registered = await provider.RegisterAsync(TestContext.Current.CancellationToken);

        Assert.Equal(endpoint, registered);
        Assert.Equal(1, distributor.Calls);
    }

    [Fact]
    public async Task No_distributor_is_an_error()
    {
        var provider = new UnifiedPushPushProvider(new FakeUnifiedPushDistributor(null));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.RegisterAsync(TestContext.Current.CancellationToken));

        Assert.Equal("No UnifiedPush distributor is registered on this device.", error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Blank_endpoint_is_reported_as_no_distributor(string endpoint)
    {
        var provider = new UnifiedPushPushProvider(new FakeUnifiedPushDistributor(endpoint));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.RegisterAsync(TestContext.Current.CancellationToken));

        Assert.Equal("No UnifiedPush distributor is registered on this device.", error.Message);
    }

    [Theory]
    [InlineData("/relative/endpoint")]
    [InlineData("push.example.invalid/endpoint")]
    [InlineData("ftp://push.example.invalid/endpoint")]
    public async Task Non_http_endpoint_is_an_error(string endpoint)
    {
        var provider = new UnifiedPushPushProvider(new FakeUnifiedPushDistributor(endpoint));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.RegisterAsync(TestContext.Current.CancellationToken));

        Assert.Equal("The UnifiedPush endpoint is not an absolute http or https URL.", error.Message);
    }

    [Fact]
    public void Null_distributor_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => new UnifiedPushPushProvider(null!));
    }
}
