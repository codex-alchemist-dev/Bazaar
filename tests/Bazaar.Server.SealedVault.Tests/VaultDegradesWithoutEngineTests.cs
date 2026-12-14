using Bazaar.Degradation;
using Bazaar.Server.Git;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.SealedVault;
using Bazaar.Server.Vault.Git;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.SealedVault.Tests;

/// <summary>
/// M10: a missing git engine or mount root degrades the Vault instead of stopping the host. The host starts, every Vault call fails closed,
/// health names the reason, and no plaintext engine is left to resolve.
/// </summary>
public sealed class VaultDegradesWithoutEngineTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-vault-degrade-" + Guid.NewGuid().ToString("N"));

    private string Mount => Path.Combine(_root, "mount");

    private string Vault => Path.Combine(Mount, "vault");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private ServiceProvider Compose(bool withEngine, bool withMountRoot)
    {
        var services = new ServiceCollection();
        if (withEngine)
        {
            services.AddSingleton<IGitProvider, LibGit2GitProvider>();
        }

        var values = new Dictionary<string, string?>
        {
            ["Memory:Vault:RepoPath"] = Vault,
            ["Bazaar:SealedVault:Name"] = "acme",
        };
        if (withMountRoot)
        {
            values["Bazaar:SealedVault:MountRoot"] = Mount;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        new SealedVaultComponent().AddServices(services, configuration);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task The_host_starts_without_a_git_engine()
    {
        using var provider = Compose(withEngine: false, withMountRoot: true);

        foreach (var hosted in provider.GetServices<IHostedService>())
        {
            await hosted.StartAsync(TestContext.Current.CancellationToken);
        }

        Assert.IsType<UnavailableSealedGitProvider>(provider.GetRequiredService<ISealedVault>());
    }

    [Fact]
    public async Task Vault_calls_fail_closed_without_a_git_engine_and_create_nothing()
    {
        using var provider = Compose(withEngine: false, withMountRoot: true);
        var git = provider.GetRequiredService<IGitProvider>();
        var ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<PartUnavailableException>(() => git.HeadAsync(Vault, ct));
        await Assert.ThrowsAsync<PartUnavailableException>(() => git.EnsureRepositoryAsync(Vault, ct));
        await Assert.ThrowsAsync<PartUnavailableException>(() => git.CommitAsync(Vault, "m", new GitIdentity("a", "a@example.invalid"), ct));
        // Nothing outside the Vault is served either: with no engine there is nothing to pass a call to.
        await Assert.ThrowsAsync<PartUnavailableException>(() => git.HeadAsync(Path.Combine(_root, "other"), ct));
        Assert.False(Directory.Exists(Vault));
    }

    [Fact]
    public async Task Vault_calls_fail_closed_without_a_mount_root_and_no_plaintext_engine_remains()
    {
        using var provider = Compose(withEngine: true, withMountRoot: false);
        var git = provider.GetRequiredService<IGitProvider>();

        await Assert.ThrowsAsync<PartUnavailableException>(() => git.HeadAsync(Vault, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(provider.GetServices<IGitProvider>(), engine => engine is LibGit2GitProvider);
        Assert.False(provider.GetRequiredService<ISealedVault>().IsMounted);
    }

    [Fact]
    public async Task Health_names_the_reason_the_vault_is_unavailable()
    {
        using var provider = Compose(withEngine: false, withMountRoot: true);
        var health = provider.GetServices<IModuleHealth>().Single(h => h.ModuleId == _manifestId);

        var readiness = await health.ReadinessAsync(TestContext.Current.CancellationToken);

        Assert.NotEqual(HealthStatus.Pass, readiness.Status);
        Assert.Contains("no git engine installed", readiness.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Health_names_the_mount_root_when_only_that_is_missing()
    {
        using var provider = Compose(withEngine: true, withMountRoot: false);
        var health = provider.GetServices<IModuleHealth>().Single(h => h.ModuleId == _manifestId);

        var readiness = await health.ReadinessAsync(TestContext.Current.CancellationToken);

        Assert.Contains("a mount root", readiness.Reason, StringComparison.Ordinal);
    }

    private const string _manifestId = "sealed-vault";
}
