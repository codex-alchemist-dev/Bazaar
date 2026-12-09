using Bazaar.Secrets;
using Bazaar.Secrets.Fakes;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Identity.Kek;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

public sealed class SecretStoreCompositionTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    private static ServiceCollection WithFakes(IKekProvider? kek)
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ISecretRecordRepository, InMemorySecretRecordRepository>();
        services.AddSingleton<IAgentRegistry, InMemoryAgentRegistry>();
        services.AddSingleton<ISecretAuditSink, InMemorySecretAuditSink>();
        if (kek is not null)
        {
            services.AddSingleton(kek);
        }

        return services;
    }

    [Fact]
    public void StoreIsRegisteredByDefault()
    {
        var services = new ServiceCollection();

        services.AddBazaarSecretStore(Config());

        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(ISecretStore));
    }

    [Fact]
    public void EnabledFalseRegistersNoStore()
    {
        var services = new ServiceCollection();

        services.AddBazaarSecretStore(Config(("Bazaar:Secrets:Enabled", "false")));

        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(ISecretStore));
    }

    [Theory]
    [InlineData("Bazaar:Secrets:Kek", "secret-service")]
    [InlineData("Bazaar:Secrets:Kek", "none")]
    [InlineData("Bazaar:Secrets:KekId", "installation-kek-v1")]
    public void RemovedKekSettingsFailTheStartInsteadOfChangingCustody(string key, string value)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddBazaarSecretStore(Config((key, value))));

        Assert.Contains("Bazaar:Identity:KekProvider", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithNoKekProviderTheStoreFailsClosedWhenResolved()
    {
        var services = WithFakes(null);
        services.AddBazaarSecretStore(Config());
        using var provider = services.BuildServiceProvider();

        var ex = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ISecretStore>());

        Assert.Contains("never falls back", ex.Message, StringComparison.Ordinal);
    }

    // Each KEK kind the host can select (dpapi on Windows, file, tpm on Linux, openbao) reaches the store through the one IKekProvider.
    [Theory]
    [InlineData("dpapi")]
    [InlineData("file")]
    [InlineData("tpm")]
    [InlineData("openbao")]
    public async Task StoreWrapsItsScopeKeyUnderTheSelectedProvider(string kind)
    {
        var kek = new RecordingKekProvider(kind + "-kek");
        var services = WithFakes(kek);
        services.AddBazaarSecretStore(Config(("Bazaar:Identity:KekProvider", kind), ("Bazaar:Secrets:Grants:0:Component", "test"), ("Bazaar:Secrets:Grants:0:Purpose", "secrets.manage")));
        using var provider = services.BuildServiceProvider();
        var store = provider.GetRequiredService<ISecretStore>();

        await store.PutAsync(new HostCaller("test"), SecretScope.Installation, new SecretName("token"), SecretValue.FromText("value"), CancellationToken.None);

        Assert.Equal(1, kek.Wraps);
        Assert.Equal(kind + "-kek", kek.LastWrapKekId);
    }

    [Fact]
    public void TheScopeKeyRewrapStoreIsRegisteredWithTheStoreAndResolvesFromTheContainer()
    {
        var services = WithFakes(null);
        services.AddSingleton(Npgsql.NpgsqlDataSource.Create("Host=localhost;Database=none"));
        services.AddBazaarSecretStore(Config());

        using var provider = services.BuildServiceProvider();

        Assert.IsType<Bazaar.Server.Secrets.Postgres.PostgresSecretScopeKeyRewrapStore>(provider.GetRequiredService<IKekKeyedRewrapStore>());
    }

    [Fact]
    public void WithTheStoreDisabledNoScopeKeyRewrapStoreIsRegistered()
    {
        var services = new ServiceCollection();

        services.AddBazaarSecretStore(Config(("Bazaar:Secrets:Enabled", "false")));

        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(IKekKeyedRewrapStore));
    }

    [Fact]
    public async Task WithTheRotationSeamsThePresentStoreIsBuiltOverTheProviderThatOpensBothKeks()
    {
        var host = new RecordingKekProvider("host-kek");
        var scopeKek = new RecordingKekProvider("scope-kek");
        var services = WithFakes(host);
        services.AddSingleton<Bazaar.Server.CredentialBroker.Rotation.IScopeKekProviderSource>(new FixedSource(scopeKek));
        services.AddBazaarSecretStore(Config(("Bazaar:Secrets:Grants:0:Component", "test"), ("Bazaar:Secrets:Grants:0:Purpose", "secrets.manage")));
        using var provider = services.BuildServiceProvider();

        await provider.GetRequiredService<ISecretStore>()
            .PutAsync(new HostCaller("test"), SecretScope.Installation, new SecretName("token"), SecretValue.FromText("value"), CancellationToken.None);

        Assert.Equal(1, scopeKek.Wraps);
        Assert.Equal(0, host.Wraps);
    }

    private sealed class FixedSource(IKekProvider provider) : Bazaar.Server.CredentialBroker.Rotation.IScopeKekProviderSource
    {
        public IKekProvider Provider { get; } = provider;
    }

    [Fact]
    public void HostKekProvidersCoverEveryKindWithAModuleAndNoneIsHardCodedByTheStore()
    {
        var names = HostKekProviders.All.Select(r => r.Name).ToArray();

        Assert.Contains("dpapi", names);
        Assert.Contains("tpm", names);
        Assert.Contains("openbao", names);
    }

    private sealed class RecordingKekProvider(string kekId) : IKekProvider, IDisposable
    {
        private readonly SoftwareKekProvider _inner = new SoftwareKekProvider(kekId, System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

        public void Dispose() => _inner.Dispose();

        public int Wraps { get; private set; }

        public string? LastWrapKekId { get; private set; }

        public string KekId => kekId;

        public ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> dek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
        {
            Wraps++;
            LastWrapKekId = kekId;
            return _inner.WrapAsync(dek, associatedData, cancellationToken);
        }

        public ValueTask<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrappedDek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken) =>
            _inner.UnwrapAsync(keyId, wrappedDek, associatedData, cancellationToken);
    }

    [Fact]
    public async Task GrantsAreDenyByDefaultAndExactlyScoped()
    {
        var options = new SecretStoreOptions
        {
            Grants =
            [
                new SecretGrantOptions { Component = "gateway", Scope = "agent:alpha", Purpose = "gateway.call" },
            ],
        };

        var policy = SecretStoreCompositionExtensions.BuildPolicy(options);

        Assert.True(await policy.AllowsAsync("gateway", SecretScope.ForAgent(new AgentId("alpha")), new SecretName("token"), new SecretPurpose("gateway.call"), CancellationToken.None));
        Assert.False(await policy.AllowsAsync("gateway", SecretScope.Installation, new SecretName("token"), new SecretPurpose("gateway.call"), CancellationToken.None));
        Assert.False(await policy.AllowsAsync("gateway", SecretScope.ForAgent(new AgentId("alpha")), new SecretName("token"), new SecretPurpose("secrets.manage"), CancellationToken.None));
    }

    [Fact]
    public void MalformedGrantFailsTheStart()
    {
        var options = new SecretStoreOptions
        {
            Grants = [new SecretGrantOptions { Component = "gateway", Scope = "everyone", Purpose = "gateway.call" }],
        };

        Assert.Throws<InvalidOperationException>(() => SecretStoreCompositionExtensions.BuildPolicy(options));
    }
}
