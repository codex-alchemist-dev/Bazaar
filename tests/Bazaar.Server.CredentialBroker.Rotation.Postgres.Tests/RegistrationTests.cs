using Bazaar.Secrets;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Secrets.Postgres;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Rotation.Postgres.Tests;

/// <summary>Which seams the provider registers, and that a class is offered only when all of its seams are present (fail closed).</summary>
public sealed class RegistrationTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    private static ServiceCollection Host(bool dataSource = true, bool secretStore = true, bool audit = true)
    {
        var services = new ServiceCollection();
        if (dataSource)
        {
            services.AddSingleton(NpgsqlDataSource.Create("Host=localhost;Database=none"));
        }

        if (secretStore)
        {
            services.AddBazaarSecretsPostgres();
            services.AddSingleton<ISecretStore>(new SecretWorld().Store);
        }

        if (audit)
        {
            services.AddSingleton<IAuditLog>(new CapturingAudit());
        }

        services.AddSingleton<IKekProvider>(new TestKek("file-kek-v1", new byte[32]));
        services.AddSingleton(new GitHubAppJwtSigner(TimeProvider.System));
        services.AddSingleton<IGitHubInstallationTokenClient>(new FakeTokenClient());
        return services;
    }

    private static string[] Offered(IServiceCollection services)
    {
        services.AddBazaarCredentialRotationClasses();
        using var provider = services.BuildServiceProvider();
        return provider.GetServices<IRotatableSecretClass>().Select(c => c.Name).Order(StringComparer.Ordinal).ToArray();
    }

    private static readonly (string, string)[] _scopeOn = [("Bazaar:CredentialBroker:Rotation:secret-scope-key:CandidateKekProvider", "dpapi")];

    // A host KEK kind that holds no generations: with no CandidateKekProvider the scope-key class is not offered.
    private static readonly (string, string) _noGenerations = ("Bazaar:Identity:KekProvider", "openbao");

    private static readonly (string, string)[] _appOn =
    [
        ("Bazaar:CredentialBroker:Rotation:github-app-key:TestInstallationId", "99"),
        ("Bazaar:CredentialBroker:Rotation:github-app-key:TestRepository", "repo"),
    ];

    [Fact]
    public void The_secret_stores_scope_key_wrap_store_resolves_from_the_container()
    {
        var services = new ServiceCollection();
        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost;Database=none"));
        services.AddSingleton(TimeProvider.System);
        services.AddBazaarSecretsPostgres();

        using var provider = services.BuildServiceProvider();

        Assert.IsType<PostgresSecretScopeKeyRewrapStore>(provider.GetRequiredService<IKekKeyedRewrapStore>());
    }

    [Fact]
    public void With_nothing_set_only_the_within_kind_scope_key_class_is_offered_and_not_the_github_app_class()
    {
        var services = Host();
        services.AddBazaarCredentialBrokerRotationPostgres(Config());

        // The default host KEK kind holds generations, so the scope keys rotate within it. No roster or issuer: the GitHub class is not offered.
        Assert.Contains(services, d => d.ServiceType == typeof(IScopeSecretSampleSource));
        Assert.Contains(services, d => d.ServiceType == typeof(IScopeKekRotationTarget));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IGitHubAppRotationRoster));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IGitHubAppKeyIssuer));
        Assert.Equal(["secret-scope-key"], Offered(services));
    }

    [Fact]
    public void A_host_kek_kind_without_generations_offers_no_scope_key_class_until_a_candidate_kind_is_set()
    {
        var off = Host();
        off.AddBazaarCredentialBrokerRotationPostgres(Config(_noGenerations));
        Assert.DoesNotContain(off, d => d.ServiceType == typeof(IScopeKekRotationTarget));
        Assert.Empty(Offered(off));

        var moveToAnotherKind = Host();
        moveToAnotherKind.AddBazaarCredentialBrokerRotationPostgres(Config(_noGenerations, _scopeOn[0]));
        Assert.Equal(["secret-scope-key"], Offered(moveToAnotherKind));
    }

    [Fact]
    public void With_no_data_source_nothing_is_registered()
    {
        var services = Host(dataSource: false, secretStore: false);
        var before = services.Count;

        services.AddBazaarCredentialBrokerRotationPostgres(Config([.. _scopeOn, .. _appOn]));

        Assert.Equal(before, services.Count);
        Assert.Empty(Offered(services));
    }

    [Fact]
    public void The_scope_key_class_is_offered_with_its_setting_and_the_secret_store_and_not_without()
    {
        var on = Host();
        on.AddBazaarCredentialBrokerRotationPostgres(Config(_scopeOn));
        Assert.Equal(["secret-scope-key"], Offered(on));

        var noStore = Host(secretStore: false);
        noStore.AddBazaarCredentialBrokerRotationPostgres(Config(_scopeOn));
        Assert.Empty(Offered(noStore));
    }

    [Fact]
    public void The_github_app_class_is_offered_only_with_the_test_installation_and_repository_the_secret_store_and_the_audit_log()
    {
        var on = Host();
        on.AddBazaarCredentialBrokerRotationPostgres(Config([.. _appOn, _noGenerations]));
        Assert.Equal(["github-app-key"], Offered(on));

        foreach (var missing in new[] { "TestInstallationId", "TestRepository" })
        {
            var partial = Host();
            partial.AddBazaarCredentialBrokerRotationPostgres(Config([.. _appOn.Where(v => !v.Item1.EndsWith(missing, StringComparison.Ordinal)), _noGenerations]));
            Assert.Empty(Offered(partial));
        }

        var noAudit = Host(audit: false);
        noAudit.AddBazaarCredentialBrokerRotationPostgres(Config([.. _appOn, _noGenerations]));
        Assert.Empty(Offered(noAudit));

        var noStore = Host(secretStore: false);
        noStore.AddBazaarCredentialBrokerRotationPostgres(Config([.. _appOn, _noGenerations]));
        Assert.Empty(Offered(noStore));
    }

    [Fact]
    public void Both_classes_are_offered_with_both_settings_and_the_upload_routes_are_contributed()
    {
        var services = Host();
        services.AddBazaarCredentialBrokerRotationPostgres(Config([.. _scopeOn, .. _appOn]));

        Assert.Equal(["github-app-key", "secret-scope-key"], Offered(services));
        Assert.Contains(services, d => d.ServiceType == typeof(Bazaar.Host.Endpoints.IModuleEndpoints));
        using var provider = services.BuildServiceProvider();
        Assert.IsType<ScopeKekRouter>(provider.GetRequiredService<IScopeKekProviderSource>());
        Assert.NotNull(provider.GetRequiredService<IGitHubAppKeyUploads>());
    }

    [Fact]
    public void Without_the_settings_no_upload_route_is_contributed()
    {
        var services = Host();
        services.AddBazaarCredentialBrokerRotationPostgres(Config());

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(Bazaar.Host.Endpoints.IModuleEndpoints));
    }

    [Theory]
    [InlineData("Bazaar:CredentialBroker:Rotation:secret-scope-key:CandidateKekProvider", "openbao")]
    [InlineData("Bazaar:CredentialBroker:Rotation:github-app-key:TestInstallationId", "abc")]
    [InlineData("Bazaar:CredentialBroker:Rotation:github-app-key:TestInstallationId", "-1")]
    public void A_malformed_setting_fails_the_start_instead_of_being_ignored(string key, string value)
    {
        Assert.Throws<InvalidOperationException>(() => Host().AddBazaarCredentialBrokerRotationPostgres(Config((key, value))));
    }

    [Fact]
    public void The_test_token_defaults_to_the_narrowest_permission_and_settings_override_it()
    {
        var defaults = RotationPostgresOptions.From(Config(_appOn));
        Assert.Equal(new Dictionary<string, string> { ["metadata"] = "read" }, defaults.TestPermissions);

        var custom = RotationPostgresOptions.From(Config([.. _appOn, ("Bazaar:CredentialBroker:Rotation:github-app-key:TestPermissions:contents", "read")]));
        Assert.Equal(new Dictionary<string, string> { ["contents"] = "read" }, custom.TestPermissions);
    }

    [Fact]
    public void The_manifest_has_a_description_and_tags()
    {
        Assert.False(string.IsNullOrWhiteSpace(CredentialBrokerRotationPostgresComponent.ManifestDefinition.Description));
        Assert.NotEmpty(CredentialBrokerRotationPostgresComponent.ManifestDefinition.TagList);
    }

    [Fact]
    public void Without_a_candidate_log_the_classes_get_the_fail_closed_stand_in()
    {
        var services = Host();
        services.AddBazaarCredentialBrokerRotationPostgres(Config(_scopeOn));
        services.AddBazaarCredentialRotationClasses();
        using var provider = services.BuildServiceProvider();

        Assert.IsType<UnavailableRotationCandidateLog>(provider.GetRequiredService<IRotationCandidateLog>());
    }
}
