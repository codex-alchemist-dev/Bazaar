using Bazaar.Server.Host.Composition;
using Bazaar.Server.Kodo.Incidents;
using Bazaar.Server.Mail.Delivery.Http;
using Cdax.Kodo.Incidents;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// A component's <c>Cdax:Modules:&lt;id&gt;:Enabled</c> value decides what the host registers for it (BAZAAR-COMPONENTS.md sections 2.3 and 3).
/// These tests read the composed service collection; nothing is built, so no database is touched.
/// </summary>
public sealed class ComponentEnabledWiringTests
{
    private static readonly string[] _freezeIds =
    [
        "agents-incident-freeze", "jobs-incident-freeze", "mail-incident-freeze", "settings-incident-freeze", "installed-modules-incident-freeze",
    ];

    private static ServiceCollection Compose(params (string Id, bool Enabled)[] overrides)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-test-" + Guid.NewGuid().ToString("N")),
            ["Bazaar:DevAuth:Enabled"] = "true",
            ["Bazaar:DevAuth:TokenSecret"] = "dev-secret-for-graph-test",
        };
        foreach (var (id, enabled) in overrides)
        {
            settings["Cdax:Modules:" + id + ":Enabled"] = enabled ? "true" : "false";
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddBazaarHostApplication(configuration);
        return services;
    }

    private static bool HasMailListenerHost(IServiceCollection services) =>
        services.Any(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType?.Name == "BuiltInMailHostedService");

    private static bool RequeueRoutesMapped(bool? enabled)
    {
        var settings = new Dictionary<string, string?>();
        if (enabled is { } on)
        {
            settings["Cdax:Modules:mail-delivery-http:Enabled"] = on ? "true" : "false";
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var builder = WebApplication.CreateBuilder();
        using var app = builder.Build();
        var mapped = app.MapBazaarMailDeliveryRequeueRoutesWhenEnabled(configuration, (_, _) => Task.FromResult(Results.Ok()));
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Any(e => e.RoutePattern.RawText == MailDeliveryRequeueRoutes.HeldPath);
        Assert.Equal(mapped, endpoints);
        return mapped;
    }

    [Fact]
    public void Mail_requeue_routes_are_mapped_only_while_the_delivery_http_component_is_enabled()
    {
        Assert.True(RequeueRoutesMapped(enabled: true));
        Assert.False(RequeueRoutesMapped(enabled: false));
        Assert.False(RequeueRoutesMapped(enabled: null)); // the component ships off by default
    }

    [Fact]
    public void Mail_builtin_listener_host_is_registered_only_while_the_component_is_enabled()
    {
        Assert.True(HasMailListenerHost(Compose(("mail-builtin", true))));
        Assert.False(HasMailListenerHost(Compose(("mail-builtin", false))));
    }

    [Fact]
    public void Mail_builtin_mailbox_store_follows_the_postgres_component()
    {
        static bool HasStore(IServiceCollection s) => s.Any(d => d.ServiceType == typeof(Bazaar.Server.Mail.BuiltIn.IMailboxStore));

        Assert.True(HasStore(Compose(("mail-builtin-postgres", true))));
        Assert.False(HasStore(Compose(("mail-builtin-postgres", false))));
    }

    [Fact]
    public void Incident_components_register_once_when_enabled_and_not_at_all_when_disabled()
    {
        var enabled = Compose();
        Assert.Equal(_freezeIds.Length, enabled.Count(d => d.ServiceType == typeof(IKodoFreezeListener)));
        Assert.Single(enabled, d => d.ServiceType == typeof(IIncidentStore));

        var disabled = Compose(_freezeIds.Append("kodo-incidents-postgres").Append("kodo-incidents").Select(id => (id, false)).ToArray());
        Assert.DoesNotContain(disabled, d => d.ServiceType == typeof(IKodoFreezeListener));
        Assert.DoesNotContain(disabled, d => d.ServiceType == typeof(IIncidentStore));
    }
}
