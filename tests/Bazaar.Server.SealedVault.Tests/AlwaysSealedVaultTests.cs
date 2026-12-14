using Bazaar.Server.Git;
using Bazaar.Server.SealedVault;
using Bazaar.Server.Vault.Git;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SealedVault.Tests;

/// <summary>The Vault is always sealed (doc 61): there is no switch, so a Vault that is configured is wrapped, with or without a setting.</summary>
public sealed class AlwaysSealedVaultTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    private static ServiceCollection WithEngine()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IGitProvider, LibGit2GitProvider>();
        return services;
    }

    private static string Root => Path.Combine(Path.GetTempPath(), "bazaar-always-sealed");

    [Fact]
    public void A_host_with_no_vault_and_no_data_root_registers_nothing()
    {
        var services = new ServiceCollection();

        new SealedVaultComponent().AddServices(services, Config());

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IGitProvider));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(ISealedVault));
    }

    [Fact]
    public void A_configured_vault_is_wrapped_without_any_enabling_setting()
    {
        var services = WithEngine();
        var mount = Path.Combine(Root, "mount");

        new SealedVaultComponent().AddServices(services, Config(
            ("Memory:Vault:RepoPath", Path.Combine(mount, "vault")),
            (SealedVaultComponent.MountRootKey, mount)));

        Assert.Contains(services, d => d.ServiceType == typeof(ISealedVault));
        Assert.Single(services, d => d.ServiceType == typeof(IGitProvider) && !d.IsKeyedService);
        Assert.Null(services.Single(d => d.ServiceType == typeof(IGitProvider)).ImplementationType);
    }

    [Fact]
    public void A_data_root_alone_puts_the_default_vault_inside_the_default_mount_root()
    {
        var services = WithEngine();

        new SealedVaultComponent().AddServices(services, Config((SealedVaultComponent.DataRootKey, Root)));

        Assert.Contains(services, d => d.ServiceType == typeof(ISealedVault));
    }

    [Fact]
    public void A_vault_outside_the_mount_root_fails_the_start()
    {
        var configuration = Config(
            ("Memory:Vault:RepoPath", Path.Combine(Root, "elsewhere", "vault")),
            (SealedVaultComponent.MountRootKey, Path.Combine(Root, "mount")));

        Assert.Throws<InvalidOperationException>(() => new SealedVaultComponent().AddServices(WithEngine(), configuration));
    }

    [Fact]
    public void A_vault_with_no_mount_root_and_no_data_root_degrades_instead_of_failing()
    {
        var configuration = Config(("Memory:Vault:RepoPath", Path.Combine(Root, "vault")));
        var services = WithEngine();

        var ex = Record.Exception(() => new SealedVaultComponent().AddServices(services, configuration));

        Assert.Null(ex);
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IGitProvider) && d.ImplementationType == typeof(LibGit2GitProvider));
        Assert.Contains(services, d => d.ServiceType == typeof(IGitProvider) && d.ImplementationInstance is UnavailableSealedGitProvider);
    }

    [Fact]
    public void A_vault_with_no_git_engine_degrades_instead_of_failing()
    {
        var configuration = Config(
            ("Memory:Vault:RepoPath", Path.Combine(Root, "mount", "vault")),
            (SealedVaultComponent.MountRootKey, Path.Combine(Root, "mount")));
        var services = new ServiceCollection();

        var ex = Record.Exception(() => new SealedVaultComponent().AddServices(services, configuration));

        Assert.Null(ex);
        Assert.Contains(services, d => d.ServiceType == typeof(ISealedVault));
    }
}
