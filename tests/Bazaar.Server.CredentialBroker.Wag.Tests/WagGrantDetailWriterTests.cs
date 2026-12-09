using System.Text.Json;
using Bazaar.Server.CredentialBroker.Grants;
using Bazaar.Server.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CredentialBroker.Wag.Tests;

public sealed class WagGrantDetailWriterTests
{
    private const string _ok =
        """{"asIssuer":"https://as.example","tokenEndpoint":"https://as.example/token","resources":["https://api.example/"],"scopes":["read","read"],"includeNickname":true}""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonElement Body(string json) => JsonElement.Parse(json);

    [Fact]
    public async Task A_valid_detail_is_saved_for_the_grant_id_with_duplicates_dropped()
    {
        var store = new InMemoryWagGrantStore();
        var writer = new WagGrantDetailWriter(store);
        var id = Guid.NewGuid();
        Assert.Null(writer.Check(CredentialKind.OAuth, Body(_ok)));

        await writer.SaveAsync(id, Body(_ok), Ct);
        store.Bind(id, "agent-1", "as-one");

        var saved = await store.GetAsync("agent-1", "as-one", Ct);
        Assert.Equal("https://as.example", saved!.AsIssuer);
        Assert.Equal(["read"], saved.Scopes);
        Assert.True(saved.IncludeNickname);
        Assert.False(saved.IncludeRoles);
    }

    [Fact]
    public void Only_an_OAuth_base_grant_may_carry_wag_detail()
    {
        Assert.NotNull(new WagGrantDetailWriter(new InMemoryWagGrantStore()).Check(CredentialKind.AppKey, Body(_ok)));
    }

    [Theory]
    [InlineData("""{"asIssuer":"http://as.example","tokenEndpoint":"https://as.example/token","resources":["https://api.example/"],"scopes":[]}""")]
    [InlineData("""{"asIssuer":"https://as.example","tokenEndpoint":"http://as.example/token","resources":["https://api.example/"],"scopes":[]}""")]
    [InlineData("""{"asIssuer":"https://as.example","tokenEndpoint":"https://as.example/token","resources":[],"scopes":[]}""")]
    [InlineData("""{"asIssuer":"https://as.example","tokenEndpoint":"https://as.example/token","resources":["not a uri"],"scopes":[]}""")]
    [InlineData("""{"asIssuer":"https://as.example","tokenEndpoint":"https://as.example/token","resources":["https://api.example/"],"scopes":["a b"]}""")]
    [InlineData("""{"asIssuer":"https://as.example","tokenEndpoint":"https://as.example/token","resources":["https://api.example/"]}""")]
    [InlineData("""{"asIssuer":"https://as.example","tokenEndpoint":"https://as.example/token","resources":["https://api.example/"],"scopes":[],"extra":1}""")]
    [InlineData("""{"asIssuer":"https://as.example","tokenEndpoint":"https://as.example/token","resources":["https://api.example/"],"scopes":[],"includeRoles":"yes"}""")]
    public void A_bad_detail_is_refused_with_a_reason(string json)
    {
        Assert.NotNull(new WagGrantDetailWriter(new InMemoryWagGrantStore()).Check(CredentialKind.OAuth, Body(json)));
    }

    [Fact]
    public void Loopback_http_is_allowed_only_when_the_operator_allowed_it()
    {
        const string loopback = """{"asIssuer":"https://as.example","tokenEndpoint":"http://127.0.0.1:9/token","resources":["https://api.example/"],"scopes":[]}""";
        Assert.NotNull(new WagGrantDetailWriter(new InMemoryWagGrantStore()).Check(CredentialKind.OAuth, Body(loopback)));
        Assert.Null(new WagGrantDetailWriter(new InMemoryWagGrantStore(), allowLoopbackHttp: true).Check(CredentialKind.OAuth, Body(loopback)));
    }

    [Fact]
    public async Task Saving_an_invalid_detail_throws_and_writes_nothing()
    {
        var store = new InMemoryWagGrantStore();
        var id = Guid.NewGuid();
        await Assert.ThrowsAsync<ArgumentException>(() => new WagGrantDetailWriter(store).SaveAsync(id, Body("{}"), Ct));
        store.Bind(id, "a", "s");
        Assert.Null(await store.GetAsync("a", "s", Ct));
    }

    [Fact]
    public void The_seam_is_registered_only_when_the_module_is_enabled()
    {
        IServiceProvider Build(string enabled)
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Wag:Enabled"] = enabled }).Build();
            var services = new ServiceCollection();
            new CredentialBrokerWagComponent().AddServices(services, config);
            return services.BuildServiceProvider();
        }

        Assert.Empty(Build("false").GetServices<IGrantDetailWriter>());
        Assert.IsType<WagGrantDetailWriter>(Assert.Single(Build("true").GetServices<IGrantDetailWriter>()));
    }

    [Fact]
    public async Task The_handler_reads_the_grant_detail_asynchronously_and_its_sync_form_never_passes_a_request()
    {
        var store = new InMemoryWagGrantStore();
        var id = Guid.NewGuid();
        await new WagGrantDetailWriter(store).SaveAsync(id, Body(_ok), Ct);
        store.Bind(id, "agent-1", "as-one");
        var handler = new WagLeaseKindHandler(store, null!, null!);
        var grant = new AgentGrant(CredentialKind.OAuth, 0, [], new Dictionary<string, string>());
        BrokerLeaseRequest Lease(string resource) =>
            new("agent-1", "as-one", "p", null, WagLeaseKindHandler.LeaseKind, [resource], new Dictionary<string, string>());

        Assert.Null(await handler.ValidateAgainstGrantAsync(Lease("https://api.example/"), grant, Ct));
        Assert.Equal(BrokerRefusal.ExceedsGrant, (await handler.ValidateAgainstGrantAsync(Lease("https://other.example/"), grant, Ct))!.Reason);
        Assert.Equal(BrokerRefusal.Unavailable, handler.ValidateAgainstGrant(Lease("https://api.example/"), grant)!.Reason);
        Assert.Equal(BrokerRefusal.ExceedsGrant, handler.ValidateAgainstGrant(Lease("https://api.example/"), grant with { CredentialKind = CredentialKind.AppKey })!.Reason);
    }
}
