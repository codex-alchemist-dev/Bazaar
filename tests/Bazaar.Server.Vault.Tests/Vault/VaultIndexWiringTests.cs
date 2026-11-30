using Bazaar.Server.Git;
using Bazaar.Server.Tests.Vault.Data;
using Bazaar.Server.Tests.Vault.Git;
using Bazaar.Server.Vault;
using Bazaar.Server.Vault.Git;
using Bazaar.Server.Vault.Index;
using Bazaar.Server.Vault.Postgres;
using Bazaar.Server.Vault.Writes;
using Bazaar.Testing.Postgres;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Tests.Vault;

/// <summary>
/// The Vault component wires the index (doc 18, "Indexing"): the writer's commit observer, and a startup catch-up to HEAD. The
/// descriptor checks run without a database; the end-to-end check needs the Vault Postgres test database and skips without one.
/// </summary>
public sealed class VaultIndexWiringTests(VaultDb db) : IClassFixture<VaultDb>
{
    private const string _vaultIdKey = "Memory:Vault:VaultId";
    private const string _repoKey = "Memory:Vault:RepoPath";
    private const string _nameKey = "Memory:Vault:WriterName";
    private const string _emailKey = "Memory:Vault:WriterEmail";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    private static string Doc(string id, string title, string body) =>
        $"---\nid: {id}\ntype: research\ntitle: {title}\n---\n{body}";

    [Fact]
    public async Task A_landed_write_moves_the_index_to_the_new_head_and_startup_catches_up_first()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        using var repo = new TempGitRepository(
            ("company/alpha.md", Doc(Guid.NewGuid().ToString(), "Alpha", "# Intro\n\nA first page.\n")));
        var vault = Guid.NewGuid();
        var config = Config(
            (_repoKey, repo.Checkout),
            (_nameKey, TempGitRepository.Writer.Name),
            (_emailKey, TempGitRepository.Writer.Email),
            (_vaultIdKey, vault.ToString()));

        var services = new ServiceCollection();
        services.AddSingleton(db.DataSource);
        services.AddSingleton<IGitProvider>(new LibGit2GitProvider());
        services.AddBazaarVaultPostgres();
        services.AddCdaxModules(config, [new VaultComponent()]);
        using var provider = services.BuildServiceProvider();

        var state = new VaultStateRepository(db.DataSource);
        var head = TempGitRepository.HeadOf(repo.Checkout);

        // Startup: every hosted service runs its start; the catch-up brings the index to HEAD.
        foreach (var hosted in provider.GetServices<IHostedService>())
        {
            await hosted.StartAsync(Ct);
        }

        Assert.Equal(head, await state.GetIndexedCommitAsync(vault, Ct));

        // A landed write: the writer's observer catches the index up to the new head before the call returns.
        var writer = provider.GetRequiredService<IVaultWriter>();
        var result = await writer.CreateDecisionAsync(
            new DecisionDraft(Guid.NewGuid(), "wired", "Wired", "Body.", "agent-ana"),
            Ct);

        Assert.Equal(TempGitRepository.HeadOf(repo.Checkout), result.NewCommit);
        Assert.Equal(result.NewCommit, await state.GetIndexedCommitAsync(vault, Ct));
    }
}

/// <summary>The Vault component's index registration (doc 18, "Indexing"), checked without a database.</summary>
public sealed class VaultIndexRegistrationTests
{
    private const string _vaultIdKey = "Memory:Vault:VaultId";
    private const string _repoKey = "Memory:Vault:RepoPath";
    private const string _nameKey = "Memory:Vault:WriterName";
    private const string _emailKey = "Memory:Vault:WriterEmail";

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    [Fact]
    public void With_a_writer_and_a_vault_id_the_component_registers_the_observer_and_the_startup_catch_up()
    {
        var services = new ServiceCollection();

        services.AddCdaxModules(
            Config((_repoKey, "/vault"), (_nameKey, "Vault Writer"), (_emailKey, "writer@example.test"), (_vaultIdKey, Guid.NewGuid().ToString())),
            [new VaultComponent()]);

        Assert.Contains(services, d => d.ServiceType == typeof(IVaultCommitObserver));
        Assert.Contains(services, d => d.ServiceType == typeof(IHostedService) && d.ImplementationFactory is not null);
        Assert.Contains(services, d => d.ServiceType == typeof(IVaultCatchUp));
    }

    [Fact]
    public void Without_a_vault_id_the_component_registers_no_observer_and_no_catch_up()
    {
        var services = new ServiceCollection();

        services.AddCdaxModules(
            Config((_repoKey, "/vault"), (_nameKey, "Vault Writer"), (_emailKey, "writer@example.test")),
            [new VaultComponent()]);

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IVaultCommitObserver));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IVaultCatchUp));
    }
}
