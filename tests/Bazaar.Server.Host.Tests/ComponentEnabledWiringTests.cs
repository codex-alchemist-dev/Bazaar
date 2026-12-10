using Bazaar.Host.Endpoints;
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

    /// <summary>The route patterns the composed <see cref="IModuleEndpoints"/> contributions map, as the host loop maps them.</summary>
    private static HashSet<string> MappedRoutes(IServiceCollection composed, string contributor)
    {
        var builder = WebApplication.CreateBuilder();
        foreach (var descriptor in composed.Where(d => d.ServiceType == typeof(IModuleEndpoints) && d.ImplementationType?.Name == contributor))
        {
            builder.Services.Add(descriptor);
        }

        using var app = builder.Build();
        app.MapBazaarModuleEndpoints();
        return ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText ?? string.Empty).ToHashSet(StringComparer.Ordinal);
    }

    [Fact]
    public void Mail_requeue_routes_are_mapped_only_while_the_delivery_http_component_is_enabled()
    {
        var id = MailDeliveryHttpComponent.ManifestDefinition.Id;
        const string contributor = "MailDeliveryHttpEndpoints";
        Assert.Contains(MailDeliveryRequeueRoutes.HeldPath, MappedRoutes(Compose((id, true)), contributor));
        Assert.DoesNotContain(MailDeliveryRequeueRoutes.HeldPath, MappedRoutes(Compose((id, false)), contributor));
        Assert.DoesNotContain(MailDeliveryRequeueRoutes.HeldPath, MappedRoutes(Compose(), "MailDeliveryHttpEndpoints")); // the component ships off by default
    }

    [Fact]
    public void A_disabled_module_loses_its_routes_and_an_enabled_one_has_them()
    {
        // BAZAAR-COMPONENTS.md section 3.2 (PROPOSED): enablement is registration, so a switched-off module maps nothing and answers 404.
        (string Id, string Route, string Contributor)[] samples =
        [
            (Bazaar.Search.Http.SearchHttpComponent.ManifestDefinition.Id, "/search", "SearchHttpEndpoints"),
            (Bazaar.Vault.Http.VaultHttpComponent.ManifestDefinition.Id, "/vault/search", "VaultHttpEndpoints"),
        ];
        foreach (var (id, route, contributor) in samples)
        {
            Assert.Contains(route, MappedRoutes(Compose((id, true)), contributor));
            Assert.DoesNotContain(route, MappedRoutes(Compose((id, false)), contributor));
        }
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

    private static int WagHandlerCount(IServiceCollection services) =>
        services.Count(d => d.ServiceType == typeof(Bazaar.Server.CredentialBroker.IBrokerLeaseKindHandler) && d.ImplementationFactory is not null);

    private static ServiceCollection ComposeWag(string? moduleEnabled, string? optionEnabled)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-test-" + Guid.NewGuid().ToString("N")),
            ["Bazaar:DevAuth:Enabled"] = "true",
            ["Bazaar:DevAuth:TokenSecret"] = "dev-secret-for-graph-test",
            ["Cdax:Modules:" + Bazaar.Server.CredentialBroker.Wag.CredentialBrokerWagComponent.ModuleId + ":Enabled"] = moduleEnabled,
            ["Bazaar:Wag:Enabled"] = optionEnabled,
        };
        var services = new ServiceCollection();
        services.AddBazaarHostApplication(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        return services;
    }

    private static ServiceCollection ComposeSetupSteps(bool enabled)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-test-" + Guid.NewGuid().ToString("N")),
            ["Bazaar:DevAuth:Enabled"] = "true",
            ["Bazaar:DevAuth:TokenSecret"] = "dev-secret-for-graph-test",
            ["Cdax:Modules:" + Bazaar.Server.Setup.Coding.CodingSetupComponent.ModuleId + ":Enabled"] = enabled ? "true" : null,
            ["Cdax:Modules:" + Bazaar.Server.Setup.Team.TeamSetupComponent.ModuleId + ":Enabled"] = enabled ? "true" : null,
        };
        var services = new ServiceCollection();
        services.AddBazaarHostApplication(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        return services;
    }

    private static bool HasStepFactory(IServiceCollection services, string stepType) =>
        services.Any(d => d.ServiceType == typeof(Cdax.Setup.ISetupStep) && d.ImplementationFactory is not null
            && d.ImplementationFactory.Method.DeclaringType?.FullName?.StartsWith(stepType, StringComparison.Ordinal) == true);

    [Fact]
    public void The_coding_and_team_setup_steps_ship_off_and_register_only_when_their_modules_are_on()
    {
        Assert.False(Bazaar.Server.Setup.Coding.CodingSetupComponent.ManifestDefinition.EnabledByDefault);
        Assert.False(Bazaar.Server.Setup.Team.TeamSetupComponent.ManifestDefinition.EnabledByDefault);

        var off = ComposeSetupSteps(enabled: false);
        var on = ComposeSetupSteps(enabled: true);

        Assert.False(HasStepFactory(off, "Bazaar.Server.Setup.Coding"));
        Assert.False(HasStepFactory(off, "Bazaar.Server.Setup.Team"));
        Assert.True(HasStepFactory(on, "Bazaar.Server.Setup.Coding"));
        Assert.True(HasStepFactory(on, "Bazaar.Server.Setup.Team"));
        Assert.Contains(on, d => d.ServiceType == typeof(Bazaar.Server.TalentPool.IToolGrantApprovalListener));
        Assert.DoesNotContain(off, d => d.ServiceType == typeof(Bazaar.Server.TalentPool.IToolGrantApprovalListener));
    }

    [Fact]
    public void The_wag_modules_ship_off_and_the_host_offers_no_wag_lease_kind_or_grant_detail_seam()
    {
        Assert.False(Bazaar.Server.CredentialBroker.Wag.CredentialBrokerWagComponent.ManifestDefinition.EnabledByDefault);
        Assert.False(Bazaar.Server.CredentialBroker.Wag.Postgres.CredentialBrokerWagPostgresComponent.ManifestDefinition.EnabledByDefault);

        var off = ComposeWag(null, null);
        Assert.Equal(0, WagHandlerCount(off));
        Assert.DoesNotContain(off, d => d.ServiceType == typeof(Bazaar.Server.CredentialBroker.Grants.IGrantDetailWriter));
        Assert.DoesNotContain(off, d => d.ServiceType == typeof(Bazaar.Server.CredentialBroker.Wag.IWagGrantStore));
    }

    [Fact]
    public void The_module_switched_on_without_the_option_still_offers_no_wag_lease_kind()
    {
        var on = ComposeWag("true", "false");

        Assert.Equal(0, WagHandlerCount(on));
        Assert.DoesNotContain(on, d => d.ServiceType == typeof(Bazaar.Server.CredentialBroker.Grants.IGrantDetailWriter));
    }

    [Fact]
    public void The_wag_lease_kind_and_grant_detail_seam_appear_only_with_the_module_and_the_option_both_on()
    {
        var on = ComposeWag("true", "true");

        Assert.Equal(1, WagHandlerCount(on));
        Assert.Single(on, d => d.ServiceType == typeof(Bazaar.Server.CredentialBroker.Grants.IGrantDetailWriter));
        Assert.Contains(on, d => d.ServiceType == typeof(Bazaar.Server.CredentialBroker.Wag.IWagGrantStore));
    }
}
