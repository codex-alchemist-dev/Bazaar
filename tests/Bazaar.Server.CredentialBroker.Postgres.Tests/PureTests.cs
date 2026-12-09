using Bazaar.Server.CredentialBroker;
using Bazaar.Server.Identity;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Postgres.Tests;

/// <summary>Tests that need no database.</summary>
public sealed class PureTests
{
    private static AgentGrant Grant(CredentialKind kind = CredentialKind.AppKey, string[]? repos = null, string level = "read") =>
        new(kind, 7, repos ?? ["repo"], new Dictionary<string, string> { ["contents"] = level });

    [Fact]
    public void Manifest_names_a_provider_and_the_embedded_migration_is_in_the_broker_namespace()
    {
        var manifest = new CredentialBrokerPostgresComponent().Manifest;

        Assert.Equal(ComponentKind.Provider, manifest.Kind);
        Assert.False(string.IsNullOrWhiteSpace(manifest.Description));
        Assert.NotEmpty(manifest.Tags ?? []);
        Assert.Contains(typeof(CredentialBrokerPostgresComponent).Assembly.GetManifestResourceNames(),
            r => r.EndsWith(".Sql.components.credential_broker.0001_credential_broker.sql", StringComparison.Ordinal));
    }

    [Fact]
    public void Owner_class_kind_is_refused_by_the_grant_writer()
    {
        Assert.Throws<ArgumentException>(() => PostgresAgentGrantStore.Validate(Grant(CredentialKind.Owner), Guid.NewGuid()));
    }

    [Fact]
    public void A_grant_write_needs_an_approval_id()
    {
        Assert.Throws<ArgumentException>(() => PostgresAgentGrantStore.Validate(Grant(), Guid.Empty));
    }

    [Theory]
    [InlineData("owner/repo", "read")]
    [InlineData("", "read")]
    [InlineData("repo", "superuser")]
    public void Malformed_repositories_and_levels_are_refused(string repo, string level)
    {
        Assert.Throws<ArgumentException>(() => PostgresAgentGrantStore.Validate(Grant(repos: [repo], level: level), Guid.NewGuid()));
    }

    [Fact]
    public void A_valid_grant_passes_validation()
    {
        PostgresAgentGrantStore.Validate(Grant(), Guid.NewGuid());
    }

    [Fact]
    public void A_stored_owner_or_unknown_kind_is_refused_on_read()
    {
        Assert.Throws<InvalidOperationException>(() => PostgresAgentGrantStore.KindFromText("owner"));
        Assert.Throws<InvalidOperationException>(() => PostgresAgentGrantStore.KindFromText("nonsense"));
        Assert.Equal(CredentialKind.AppKey, PostgresAgentGrantStore.KindFromText("appkey"));
    }

    [Fact]
    public void Grant_json_round_trips()
    {
        var repos = PostgresAgentGrantStore.ReadRepositories(PostgresAgentGrantStore.WriteRepositories(["b", "a"]));
        var perms = PostgresAgentGrantStore.ReadPermissions(PostgresAgentGrantStore.WritePermissions(new Dictionary<string, string> { ["x"] = "write" }));

        Assert.Equal(["a", "b"], repos);
        Assert.Equal("write", perms["x"]);
    }

    [Fact]
    public void Kind_text_round_trips_for_every_leasable_kind()
    {
        foreach (var kind in Enum.GetValues<CredentialKind>().Where(k => k != CredentialKind.Owner))
        {
            Assert.Equal(kind, PostgresAgentGrantStore.KindFromText(PostgresAgentGrantStore.KindToText(kind)));
        }
    }

    [Fact]
    public void Registration_without_a_data_source_registers_nothing()
    {
        var services = new ServiceCollection();

        services.AddBazaarCredentialBrokerPostgres();

        Assert.Empty(services);
    }

    [Fact]
    public void Registration_with_a_data_source_binds_the_stores_and_the_writer_only_with_a_transactional_audit_log()
    {
        var dataSource = NpgsqlDataSource.Create("Host=localhost;Database=none");
        var services = new ServiceCollection().AddSingleton(dataSource);
        services.AddBazaarCredentialBrokerPostgres();
        Assert.Contains(services, d => d.ServiceType == typeof(IBrokerRevocationStore));
        Assert.Contains(services, d => d.ServiceType == typeof(IRotationStateStore));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IAgentGrantAdmin));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IAgentGrantSource));

        var withAudit = new ServiceCollection().AddSingleton(dataSource).AddSingleton<ITransactionalAuditLog>(new RecordingAudit());
        withAudit.AddBazaarCredentialBrokerPostgres();
        Assert.Contains(withAudit, d => d.ServiceType == typeof(IAgentGrantAdmin));
        Assert.Contains(withAudit, d => d.ServiceType == typeof(IAgentGrantSource));
    }
}
