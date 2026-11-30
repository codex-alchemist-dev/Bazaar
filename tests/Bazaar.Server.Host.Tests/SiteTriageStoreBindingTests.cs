using Bazaar.Server.Council.SiteAccess;
using Bazaar.Server.Council.SiteAccess.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

public sealed class SiteTriageStoreBindingTests
{
    [Fact]
    public void Site_access_alone_binds_an_in_memory_triage_store_so_the_motion_service_resolves()
    {
        var services = new ServiceCollection();

        new CouncilSiteAccessComponent().AddServices(services, new ConfigurationBuilder().Build());

        Assert.Equal(typeof(InMemorySiteTriageStore), services.Single(d => d.ServiceType == typeof(ISiteTriageStore)).ImplementationType);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_postgres_provider_wins_in_either_registration_order(bool providerFirst)
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder().Build();

        if (providerFirst)
        {
            new CouncilSiteAccessPostgresComponent().AddServices(services, config);
            new CouncilSiteAccessComponent().AddServices(services, config);
        }
        else
        {
            new CouncilSiteAccessComponent().AddServices(services, config);
            new CouncilSiteAccessPostgresComponent().AddServices(services, config);
        }

        Assert.Equal(typeof(PostgresSiteTriageStore), services.Last(d => d.ServiceType == typeof(ISiteTriageStore)).ImplementationType);
    }
}
