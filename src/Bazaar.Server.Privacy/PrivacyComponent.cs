using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Privacy;

/// <summary>
/// The privacy-law compliance settings and the join notice service as a Bazaar Component (docs/design/32, section 9). The service
/// needs <c>ISettingStore</c> and <c>IAuditLog</c> from the host. Nothing calls it yet: instance-level human creation has no event
/// to subscribe to, so the code that adds a human member calls <see cref="IJoinNoticeService.HumanJoinedAsync"/>.
/// </summary>
public sealed class PrivacyComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "privacy",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:privacy"],
        Description: "Privacy profile and overlay settings, join notice and consent audit.",
        Tags: ["privacy", "compliance"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddSingleton<ISettingContribution, PrivacySettingContribution>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IJoinNoticeService, JoinNoticeService>();
    }
}
