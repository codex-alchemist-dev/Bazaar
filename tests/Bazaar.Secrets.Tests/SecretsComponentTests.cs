using Bazaar.Server.Secrets;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Secrets.Tests;

public sealed class SecretsComponentTests
{
    [Fact]
    public void Manifest_declares_the_secrets_feature()
    {
        var manifest = new SecretsComponent().Manifest;

        Assert.Equal("secrets", manifest.Id);
        Assert.Equal(ComponentKind.Feature, manifest.Kind);
        Assert.Contains("feature:secrets", manifest.Provides);
    }

    [Fact]
    public async Task Degrades_and_fails_closed_when_read_if_no_platform_resolver_is_registered()
    {
        // Module degradation (docs/design/BAZAAR-COMPONENTS.md section 4.3): the host starts without a platform provider, env: and file:
        // still resolve, and a dpapi: or systemd-creds: reference fails when it is read, naming the reference.
        var services = new ServiceCollection();
        new SecretsComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var resolver = provider.GetRequiredService<ISecretResolver>();

        Assert.True(resolver.CanResolve("env:BAZAAR_SECRETS_TEST"));
        Assert.False(resolver.CanResolve("dpapi:database"));
        var error = await Assert.ThrowsAsync<SecretResolutionException>(
            async () => await resolver.ResolveAsync("dpapi:database", TestContext.Current.CancellationToken));
        Assert.Contains("dpapi:database", error.Message);
    }

    [Fact]
    public async Task Composes_the_bootstrap_resolver_with_a_registered_platform_resolver()
    {
        var services = new ServiceCollection();
        new SecretsComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddSingleton<IPlatformSecretResolver>(new FakePlatformResolver());
        using var provider = services.BuildServiceProvider();

        var resolver = provider.GetRequiredService<ISecretResolver>();

        Assert.True(resolver.CanResolve("fake:anything"));
        Assert.Equal("platform-value", await resolver.ResolveAsync("fake:anything", CancellationToken.None));
        Assert.True(resolver.CanResolve("env:PATH"));
    }

    private sealed class FakePlatformResolver : IPlatformSecretResolver
    {
        public bool CanResolve(string reference) => reference.StartsWith("fake:", StringComparison.Ordinal);

        public ValueTask<string> ResolveAsync(string reference, CancellationToken cancellationToken) => ValueTask.FromResult("platform-value");
    }
}
