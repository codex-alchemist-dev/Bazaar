using Bazaar.Degradation;
using Bazaar.Server.Git;
using Bazaar.Server.Vault.Git;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SealedVault.Tests;

/// <summary>Enabled without the sealed git services: the Vault refuses (fail closed), other repositories are untouched.</summary>
public sealed class SealedVaultDegradationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-sealedvault-degrade-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private ServiceProvider Build()
    {
        var mount = Path.Combine(_dir, "mnt");
        var services = new ServiceCollection();
        services.AddSingleton<IGitProvider, LibGit2GitProvider>();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:SealedVault:Enabled"] = "true",
            ["Bazaar:SealedVault:Name"] = "acme",
            ["Bazaar:SealedVault:MountRoot"] = mount,
            ["Bazaar:SealedVault:MountRootAttested"] = "true",
            ["Memory:Vault:RepoPath"] = Path.Combine(mount, "vault"),
        }).Build();
        new SealedVaultComponent().AddServices(services, config);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Without_the_sealed_services_every_vault_git_call_refuses_and_nothing_is_created()
    {
        Directory.CreateDirectory(_dir);
        await using var provider = Build();
        var git = provider.GetRequiredService<IGitProvider>();
        var vault = Path.Combine(_dir, "mnt", "vault");

        Assert.IsType<UnavailableSealedGitProvider>(git);
        await Assert.ThrowsAsync<PartUnavailableException>(() => git.HeadAsync(vault, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<PartUnavailableException>(() => git.CommitAsync(vault, "m", new GitIdentity("a", "a@example.invalid"), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<PartUnavailableException>(() => git.AddWorktreeAsync(vault, "b", Path.Combine(_dir, "mnt", "wt"), TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(vault));
        Assert.False(Directory.Exists(Path.Combine(_dir, "mnt", "wt")));
    }

    [Fact]
    public async Task Without_the_sealed_services_the_sealed_vault_reports_faulted_and_will_not_mount()
    {
        Directory.CreateDirectory(_dir);
        await using var provider = Build();
        var vault = provider.GetRequiredService<ISealedVault>();

        Assert.False(vault.IsMounted);
        Assert.True(vault.IsFaulted);
        Assert.Equal("vault:acme", vault.Scope);
        await Assert.ThrowsAsync<PartUnavailableException>(() => vault.EnsureMountedAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Without_the_sealed_services_repositories_outside_the_mount_pass_through()
    {
        Directory.CreateDirectory(_dir);
        await using var provider = Build();
        var git = provider.GetRequiredService<IGitProvider>();
        var other = Path.Combine(_dir, "other-repo");
        LibGit2Sharp.Repository.Init(other);

        var ex = await Record.ExceptionAsync(() => git.ListWorktreesAsync(other, TestContext.Current.CancellationToken));
        Assert.Null(ex);
    }
}
