using Bazaar.Server.Athanor;
using Bazaar.Server.Git;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Athanor.Vault.Tests;

/// <summary>Without athanor, the git provider or the Vault writer the adapter degrades instead of failing.</summary>
public sealed class VaultDegradationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static VaultEditorOptions Options() =>
        new("vault", Path.Combine(Path.GetTempPath(), "athanor-vault-degrade-never-created"), Path.Combine(Path.GetTempPath(), "athanor-vault-degrade-wt"), new GitIdentity("Athanor", "athanor@example.test"));

    [Fact]
    public void Without_athanor_the_adapter_registers_nothing_and_does_not_throw()
    {
        var services = new ServiceCollection();

        var result = services.AddBazaarAthanorVault(Options());

        Assert.Same(services, result);
        Assert.Empty(services);
    }

    [Fact]
    public async Task Without_the_git_provider_and_writer_the_vault_workspace_is_unavailable_and_others_are_untouched()
    {
        var services = new ServiceCollection();
        services.AddBazaarAthanor();
        services.AddBazaarAthanorVault(Options());
        using var provider = services.BuildServiceProvider();
        var store = provider.GetRequiredService<IEditorWorkspaceStore>();

        Assert.IsType<UnavailableVaultEditorWorkspaceStore>(store);
        await Assert.ThrowsAsync<EditorStoreUnavailableException>(async () => await store.GetWorkspaceAsync("vault", Ct));
        await Assert.ThrowsAsync<EditorStoreUnavailableException>(async () => await store.ReadAsync("vault", "a.md", 100, Ct));
        await Assert.ThrowsAsync<EditorStoreUnavailableException>(async () => await store.WriteAsync("vault", "a.md", "r", [1], Ct));
        await Assert.ThrowsAsync<EditorStoreUnavailableException>(async () => await store.CreateAsync("vault", "a.md", [1], Ct));
        Assert.Null(await store.GetWorkspaceAsync("some-other-workspace", Ct));
    }
}
