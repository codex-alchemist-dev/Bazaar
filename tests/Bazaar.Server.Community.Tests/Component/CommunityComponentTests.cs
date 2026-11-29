using Bazaar.Server.Community.Drafts;
using Bazaar.Server.Community.Observatory;
using Bazaar.Server.Community.Postgres;
using Bazaar.Server.Community.Profile;
using Bazaar.Server.Community.Quotas;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Community.Tests.Component;

public class CommunityComponentTests
{
    [Fact]
    public void Manifest_names_the_community_namespace_and_depends_on_nothing()
    {
        var manifest = new CommunityComponent().Manifest;

        Assert.Equal("community", manifest.Id);
        Assert.Equal("community", manifest.MigrationNamespace);
        Assert.Empty(manifest.DependsOn);
        Assert.Equal(ComponentKind.Feature, manifest.Kind);
    }

    [Fact]
    public void Registers_the_freeze_store_when_the_component_is_enabled()
    {
        var services = new ServiceCollection();

        services.AddCdaxModules(new ConfigurationBuilder().Build(), [new CommunityComponent()]);

        using var provider = services.BuildServiceProvider();
        Assert.IsType<InMemoryCommunityFreezeStore>(provider.GetRequiredService<ICommunityFreezeStore>());
    }

    [Fact]
    public void Draft_services_register_and_wait_for_the_host_bound_dependencies()
    {
        var services = new ServiceCollection();
        services.AddCdaxModules(new ConfigurationBuilder().Build(), [new CommunityComponent()]);
        using var provider = services.BuildServiceProvider();

        // Without the host's data source, key registry, adapters and policy source, resolving a draft service reports "not configured".
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ICommunityDraftStore>());
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<CommunityDraftDecisionHandler>());
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ICommunityDraftCreator>());
        Assert.NotNull(provider.GetRequiredService<DisclosureOptions>());
        Assert.NotNull(provider.GetRequiredService<CommunityDraftOptions>());
    }

    [Fact]
    public void The_expiry_service_is_a_hosted_service_and_the_sweeper_waits_for_host_dependencies()
    {
        var services = new ServiceCollection();
        services.AddCdaxModules(new ConfigurationBuilder().Build(), [new CommunityComponent()]);
        using var provider = services.BuildServiceProvider();

        Assert.Contains(provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>(), s => s is CommunityDraftExpiryService);
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ICommunityDraftExpirySweeper>());
    }

    [Fact]
    public void Draft_store_resolves_over_the_shared_data_source_when_the_postgres_provider_is_added()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Npgsql.NpgsqlDataSource.Create("Host=localhost;Database=none"));
        services.AddCdaxModules(new ConfigurationBuilder().Build(), [new CommunityComponent()]);
        services.AddBazaarCommunityPostgres();
        using var provider = services.BuildServiceProvider();

        Assert.IsType<NpgsqlCommunityDraftStore>(provider.GetRequiredService<ICommunityDraftStore>());
        Assert.IsType<NpgsqlCommunityLogReader>(provider.GetRequiredService<ICommunityLogReader>());
    }

    [Fact]
    public void The_component_alone_registers_no_npgsql_store()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Npgsql.NpgsqlDataSource.Create("Host=localhost;Database=none"));
        services.AddCdaxModules(new ConfigurationBuilder().Build(), [new CommunityComponent()]);
        using var provider = services.BuildServiceProvider();

        // The log reader is absent (the route answers 503), and the draft store waits for the Postgres provider.
        Assert.Null(provider.GetService<ICommunityLogReader>());
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ICommunityDraftStore>());
    }
}
