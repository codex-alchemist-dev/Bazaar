using Bazaar.Server.Calendar.Postgres;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Calendar.Tests;

public sealed class CalendarComponentTests
{
    [Fact]
    public void Manifest_exposes_the_calendar_feature_and_requires_gc()
    {
        var manifest = new CalendarComponent().Manifest;

        Assert.Equal("calendar", manifest.Id);
        Assert.Equal(ComponentKind.Feature, manifest.Kind);
        Assert.Equal(["gc"], manifest.DependsOn);
        Assert.Equal(["feature:company-calendar"], manifest.Provides);
    }

    [Fact]
    public void Registers_calendar_services()
    {
        var services = new ServiceCollection();

        new CalendarComponent().AddServices(services, new ConfigurationBuilder().Build());

        Assert.Contains(services, d => d.ServiceType == typeof(ICalendarService) && d.ImplementationType == typeof(CalendarService));
        // The store is the Postgres provider's job; the feature component must not build it.
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(ICalendarEventStore));
    }

    [Fact]
    public void Postgres_registration_provides_the_event_store()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=localhost;Database=unused;Username=unused");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddBazaarCalendarPostgres();

        using var provider = services.BuildServiceProvider();

        Assert.IsType<CalendarRepository>(provider.GetRequiredService<ICalendarEventStore>());
        Assert.Same(provider.GetRequiredService<ICalendarEventStore>(), provider.GetRequiredService<ICalendarEventStore>());
    }
}
