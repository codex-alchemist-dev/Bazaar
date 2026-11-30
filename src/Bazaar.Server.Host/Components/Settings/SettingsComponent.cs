using System.Text.Json.Nodes;
using Bazaar.Server.Gateway;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Settings;
using Bazaar.Server.Settings.Postgres;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Host.Components.Settings;

/// <summary>
/// Settings as a Bazaar Component (docs/design/BAZAAR-COMPONENTS.md). Registers the <see cref="SettingRegistry"/> composed from the built-in
/// keys and every <see cref="ISettingContribution"/> the enabled components register (resolved lazily, so order does not matter), the Postgres-backed
/// <see cref="ISettingStore"/>, and an <see cref="ISettingAuditSink"/> that writes each setting change into <see cref="IAuditLog"/>.
/// The gateway keys (doc 05) arrive as a contribution, <see cref="GatewaySettingContribution"/>, registered here by the host: Bazaar.Server
/// cannot reference Bazaar.Server.Gateway, so the built-in keys leave them out.
/// It depends on <c>audit</c> because the sink appends to the audit log, so the kernel starts audit first.
/// </summary>
public sealed class SettingsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "settings",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["audit"],
        Provides: ["feature:settings"],
        Description: "Settings registry built from built-in keys and module contributions, stored in Postgres, with each change written to the audit log.",
        Tags: ["settings", "audit"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, GatewaySettingContribution>());
        services.TryAddSingleton<SettingRegistry>(sp => BuiltInSettingRegistries.WithContributions(sp.GetServices<ISettingContribution>()));
        services.TryAddSingleton<ISettingAuditSink, AuditLogSettingSink>();
        services.AddBazaarSettingsPostgres();
    }
}

/// <summary>
/// Writes each <see cref="SettingChangeAudit"/> as one <see cref="AuditEntry"/> with kind <c>setting.change</c>. The payload is a
/// JSON object whose fields carry every value of the change. Values stay as the strings the store produced, so a value that
/// is not valid JSON (the store keeps the raw text) still round-trips unchanged.
/// </summary>
internal sealed class AuditLogSettingSink(IAuditLog log, TimeProvider clock) : ISettingAuditSink
{
    /// <summary>The audit kind for a setting write attempt.</summary>
    public const string Kind = "setting.change";

    public Task AppendAsync(SettingChangeAudit change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        var payload = new JsonObject
        {
            ["key"] = change.Key,
            ["scope"] = change.Scope.ToString().ToLowerInvariant(),
            ["scopeId"] = change.ScopeId,
            ["outcome"] = change.Outcome.ToString(),
            ["oldValueJson"] = change.OldValueJson,
            ["newValueJson"] = change.NewValueJson,
            ["reason"] = change.Reason,
        };
        return log.AppendAsync(new AuditEntry(clock.GetUtcNow(), change.Actor.ToString(), Kind, payload.ToJsonString()), cancellationToken);
    }
}
