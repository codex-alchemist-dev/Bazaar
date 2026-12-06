using Bazaar.Server.Git;
using Bazaar.Server.SealedVault;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.SealedVault.Tests;

/// <summary>A host with a Vault and no sealed Vault is refused (doc 61, DECISIONS-LOG round 30); only an audited Development opt-out passes.</summary>
[Collection("DOTNET_ENVIRONMENT")]
public sealed class RequiredSealedVaultTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    private static void Add(IConfiguration configuration, ServiceCollection? services = null) =>
        new SealedVaultComponent().AddServices(services ?? new ServiceCollection(), configuration);

    private static T WithEnvironment<T>(string? value, Func<T> run)
    {
        var before = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");
        Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", value);
        try
        {
            return run();
        }
        finally
        {
            Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", before);
        }
    }

    [Fact]
    public void A_vault_without_the_sealed_vault_is_refused()
    {
        var ex = WithEnvironment("Production", () => Assert.Throws<InvalidOperationException>(() => Add(Config(("Memory:Vault:RepoPath", "/data/vault")))));

        Assert.StartsWith(SealedVaultComponent.RefusalReason, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_host_with_no_vault_is_not_affected()
    {
        WithEnvironment<object?>("Production", () =>
        {
            Add(Config());
            return null;
        });
    }

    [Fact]
    public void An_enabled_sealed_vault_with_no_vault_configured_starts_and_registers_nothing()
    {
        var services = new ServiceCollection();

        WithEnvironment<object?>("Production", () =>
        {
            Add(Config((SealedVaultComponent.EnabledKey, "true"), (SealedVaultComponent.NameKey, "company"), (SealedVaultComponent.MountRootKey, "/data/vault-mount")), services);
            return null;
        });

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IGitProvider));
    }

    [Fact]
    public void The_dev_opt_out_is_ignored_outside_a_development_environment()
    {
        var configuration = Config(("Memory:Vault:RepoPath", "/data/vault"), (SealedVaultComponent.DevOptOutKey, "true"));

        var ex = WithEnvironment("Production", () => Assert.Throws<InvalidOperationException>(() => Add(configuration)));

        Assert.StartsWith(SealedVaultComponent.RefusalReason, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_dev_opt_out_in_development_passes_and_registers_the_audit_entry()
    {
        var configuration = Config(("Memory:Vault:RepoPath", "/data/vault"), (SealedVaultComponent.DevOptOutKey, "true"));
        var services = new ServiceCollection();

        WithEnvironment<object?>("Development", () =>
        {
            Add(configuration, services);
            return null;
        });

        Assert.Contains(services, d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(SealedVaultDevOptOutAudit));
    }
}
