using System.Security.Cryptography;
using Bazaar.Secrets.Fakes;
using Bazaar.Server.Secrets;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Secrets.Tests;

/// <summary>Provider keys live in the secret store (doc 14): resolution through the chain, the default grant, and the one-time import.</summary>
public sealed class ProviderKeyTests : IDisposable
{
    private const string _planted = "sk-ant-api-planted-4471";
    private static readonly HostCaller _admin = new("admin");

    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-11-30T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    private readonly SoftwareKekProvider _kek = new("kek-test", RandomNumberGenerator.GetBytes(32));
    private readonly SecretStore _store;

    public ProviderKeyTests()
    {
        // The operator grants only the admin; the provider key grants come from the default policy wrapper.
        var policy = new ProviderKeySecretPolicy(new StaticSecretPolicy([new("admin", SecretScope.Installation.Key, null, SecretPurposes.Manage)]));
        _store = new SecretStore(_kek, new InMemorySecretRecordRepository(), new InMemoryAgentRegistry(_time), policy, new InMemorySecretAuditSink(), _time);
    }

    public void Dispose() => _kek.Dispose();

    private static BootstrapSecretResolver Env(string? value) =>
        new BootstrapSecretResolver(name => name == "OLD_KEY" ? value : null);

    private Task<string> ReadStoredAsync(string provider) =>
        new SecretStoreResolver(_store).ResolveAsync(ProviderKeyReference.For(provider), CancellationToken.None).AsTask();

    [Fact]
    public async Task TheDefaultGrantLetsTheResolverReadAProviderKey()
    {
        await _store.PutAsync(_admin, SecretScope.Installation, new SecretName("providers.anthropic.key"), SecretValue.FromText(_planted), CancellationToken.None);

        Assert.Equal(_planted, await ReadStoredAsync("anthropic"));
    }

    [Fact]
    public async Task TheDefaultGrantCoversProviderKeysOnly()
    {
        await _store.PutAsync(_admin, SecretScope.Installation, new SecretName("mail.password"), SecretValue.FromText("hunter2"), CancellationToken.None);

        await Assert.ThrowsAsync<SecretResolutionException>(
            () => new SecretStoreResolver(_store).ResolveAsync("secret://bazaar/mail/password", CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task TheChainResolvesStoreReferencesThroughTheDeferredStore()
    {
        await _store.PutAsync(_admin, SecretScope.Installation, new SecretName("providers.freellmapi.key"), SecretValue.FromText(_planted), CancellationToken.None);
        var chain = new CompositeSecretResolver([new BootstrapSecretResolver(_ => null), new DeferredSecretStoreResolver(() => _store)]);

        Assert.Equal(_planted, await chain.ResolveAsync(ProviderKeyReference.For("freellmapi"), CancellationToken.None));
    }

    [Fact]
    public async Task WithoutAStoreTheChainFailsClosedAndNamesTheCause()
    {
        var chain = new DeferredSecretStoreResolver(() => null);

        var ex = await Assert.ThrowsAsync<SecretResolutionException>(
            () => chain.ResolveAsync(ProviderKeyReference.For("anthropic"), CancellationToken.None).AsTask());
        Assert.Contains("Bazaar:Secrets:Kek", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALegacyEnvReferenceIsImportedOnceAndThenTheStoreWins()
    {
        using var migrator = new ProviderKeyMigrator(() => _store, Env(_planted));

        var reference = await migrator.EffectiveAsync("anthropic", "env:OLD_KEY", CancellationToken.None);
        Assert.Equal(ProviderKeyReference.For("anthropic"), reference);
        Assert.Equal(_planted, await ReadStoredAsync("anthropic"));

        // The variable changes later: the stored key is not overwritten, so the store is the only source from now on.
        using var later = new ProviderKeyMigrator(() => _store, Env("sk-ant-api-other"));
        await later.EffectiveAsync("anthropic", "env:OLD_KEY", CancellationToken.None);
        Assert.Equal(_planted, await ReadStoredAsync("anthropic"));
    }

    [Fact]
    public async Task AnUnsetLegacyVariableImportsNothingAndLeavesTheStoreReference()
    {
        using var migrator = new ProviderKeyMigrator(() => _store, Env(null));

        Assert.Equal(ProviderKeyReference.For("claude-code"), await migrator.EffectiveAsync("claude-code", "env:OLD_KEY", CancellationToken.None));
        await Assert.ThrowsAsync<SecretResolutionException>(() => ReadStoredAsync("claude-code"));
    }

    [Fact]
    public async Task ALegacyReferenceWithoutAStoreFailsClosed()
    {
        using var migrator = new ProviderKeyMigrator(() => null, Env(_planted));

        var ex = await Assert.ThrowsAsync<SecretResolutionException>(
            () => migrator.EffectiveAsync("anthropic", "env:OLD_KEY", CancellationToken.None).AsTask());
        Assert.DoesNotContain(_planted, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StoreReferencesPassThroughAndEmptyMeansTheCanonicalOne()
    {
        using var migrator = new ProviderKeyMigrator(() => _store, Env(null));

        Assert.Equal("secret://bazaar/providers/anthropic/other", await migrator.EffectiveAsync("anthropic", "secret://bazaar/providers/anthropic/other", CancellationToken.None));
        Assert.Equal(ProviderKeyReference.For("anthropic"), await migrator.EffectiveAsync("anthropic", " ", CancellationToken.None));
        await Assert.ThrowsAsync<SecretResolutionException>(() => migrator.EffectiveAsync("anthropic", "dpapi:abc", CancellationToken.None).AsTask());
    }
}
