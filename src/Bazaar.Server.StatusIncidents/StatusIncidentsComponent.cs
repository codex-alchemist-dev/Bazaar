using Bazaar.Server.Modules.Health;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.StatusIncidents;

/// <summary>
/// Status incidents (docs/design/77-status-incidents-and-support.md): the optional, public, static status page published to sinks.
/// This module holds the logic; sinks, the Kodo bridge and subscribers are separate modules. Every port without a production binding
/// fails closed: no deny-set source means the linter blocks, no signer means a signed publish is refused, no capability checker means
/// nobody may author, no approval gate means nothing is approved. The SQL (<c>Sql/components/status_incidents/</c>) is embedded here; the
/// default stores are in memory until a Postgres store binds <see cref="IStatusComponentStore"/>, <see cref="IStatusIncidentStore"/> and
/// <see cref="IStatusSnapshotStore"/>. The doc names the folder <c>status-incidents</c>; the migration namespace is the snake_case form
/// the kernel derives (<see cref="ComponentManifest.MigrationNamespace"/>).
/// </summary>
public sealed class StatusIncidentsComponent : ICdaxModule
{
    /// <summary>Configuration key of the local cache directory (doc 77 section 7.4). Unset means no local cache.</summary>
    public const string CacheDirectoryKey = "Bazaar:StatusIncidents:CacheDirectory";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "status-incidents",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["audit", "identity"],
        Provides: ["feature:status-incidents"],
        SoftDependsOn: ["kodo", "web-admin"],
        EnabledByDefault: false,
        Description: "Optional public status page: coarse component states, uptime and staff-written incidents, published as a static snapshot to sink modules.",
        Tags: ["status", "public", "optional"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Of("statusincidents.stores", sp => StoresBound(sp) ? ProbeOutcome.Ok : ProbeOutcome.NotWired),
            new ModuleProbe("statusincidents.snapshot.age", (sp, ct) => StoresBound(sp) ? SnapshotAgeAsync(sp, ct) : NotWired()),
            new ModuleProbe("statusincidents.signer", (sp, ct) => StoresBound(sp) ? SignerAsync(sp, ct) : NotWired()),
            new ModuleProbe("statusincidents.cache.writable", CacheWritableAsync),
            new ModuleProbe("statusincidents.sinks.fresh", (sp, ct) => StoresBound(sp) ? SinksFreshAsync(sp, ct) : NotWired()));
        AddBazaarStatusIncidents(services);

        var cacheDirectory = configuration[CacheDirectoryKey];
        if (!string.IsNullOrWhiteSpace(cacheDirectory))
        {
            services.TryAddSingleton(new StatusLocalCache(cacheDirectory));
            services.TryAddSingleton<OfflineStatusUpdater>();
        }
    }

    /// <summary>Registers the module's services and fail-closed defaults for every port with no production binding.</summary>
    public static IServiceCollection AddBazaarStatusIncidents(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, StatusIncidentsSettingContribution>());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IStatusOptionsProvider, DefaultStatusOptionsProvider>();
        // No default stores: a host binds the Postgres providers (the SQL ships here). Until then resolving a store fails with a clear message.
        services.TryAddSingleton<IStatusComponentStore>(_ => throw Unbound(nameof(IStatusComponentStore)));
        services.TryAddSingleton<IStatusIncidentStore>(_ => throw Unbound(nameof(IStatusIncidentStore)));
        services.TryAddSingleton<IStatusSnapshotStore>(_ => throw Unbound(nameof(IStatusSnapshotStore)));
        services.TryAddSingleton<IDenySetSource, FailClosedDenySetSource>();
        services.TryAddSingleton<IPublicTextLinter, PublicTextLinter>();
        services.TryAddSingleton<ISnapshotSigner, UnavailableSnapshotSigner>();
        services.TryAddSingleton<IStatusCapabilityChecker, DenyAllCapabilityChecker>();
        services.TryAddSingleton<IPublishApprovalGate, DenyAllPublishApprovalGate>();
        services.TryAddSingleton<StatusAudit>();
        services.TryAddSingleton<ComponentAggregator>();
        services.TryAddSingleton<SnapshotBuilder>();
        services.TryAddSingleton<SnapshotPublisher>();
        services.TryAddSingleton<IIncidentService, IncidentService>();
        // The heartbeat runs only when the stores are bound; otherwise it stays dormant and health reports not wired.
        services.AddSingleton<Microsoft.Extensions.Hosting.IHostedService>(sp =>
            StoresBound(sp) ? ActivatorUtilities.CreateInstance<StatusHeartbeatService>(sp) : new DormantHostedService());
        return services;
    }

    private static InvalidOperationException Unbound(string port) =>
        new($"No {port} is bound. Bind a store provider for status-incidents (the SQL is embedded in Bazaar.Server.StatusIncidents).");

    private static bool StoresBound(IServiceProvider sp)
    {
        try
        {
            _ = sp.GetService<IStatusComponentStore>();
            _ = sp.GetService<IStatusIncidentStore>();
            _ = sp.GetService<IStatusSnapshotStore>();
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static ValueTask<ProbeOutcome> NotWired() => ValueTask.FromResult(ProbeOutcome.NotWired);

    /// <summary>A hosted service that does nothing, bound in place of a worker whose stores are not bound.</summary>
    private sealed class DormantHostedService : Microsoft.Extensions.Hosting.BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
    }

    private static async ValueTask<ProbeOutcome> SnapshotAgeAsync(IServiceProvider sp, CancellationToken ct)
    {
        if (!sp.GetRequiredService<IStatusOptionsProvider>().Current.Enabled)
        {
            return ProbeOutcome.NotWired;
        }

        var last = await sp.GetRequiredService<IStatusSnapshotStore>().LastSnapshotAsync(ct).ConfigureAwait(false);
        return last is not null && sp.GetRequiredService<TimeProvider>().GetUtcNow() <= last.ValidUntil ? ProbeOutcome.Ok : ProbeOutcome.NotWired;
    }

    private static async ValueTask<ProbeOutcome> SignerAsync(IServiceProvider sp, CancellationToken ct)
    {
        var outcome = await sp.GetRequiredService<SnapshotPublisher>().PreflightAsync(ct).ConfigureAwait(false);
        return outcome switch
        {
            null => ProbeOutcome.Ok,
            PublishOutcome.Disabled => ProbeOutcome.NotWired,
            _ => ProbeOutcome.Broken,
        };
    }

    private static ValueTask<ProbeOutcome> CacheWritableAsync(IServiceProvider sp, CancellationToken ct)
    {
        var cache = sp.GetService<StatusLocalCache>();
        if (cache is null)
        {
            return ValueTask.FromResult(ProbeOutcome.NotWired);
        }

        try
        {
            Directory.CreateDirectory(cache.Directory);
            var probe = Path.Combine(cache.Directory, ".probe");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return ValueTask.FromResult(ProbeOutcome.Ok);
        }
        catch (IOException)
        {
            return ValueTask.FromResult(ProbeOutcome.Broken);
        }
        catch (UnauthorizedAccessException)
        {
            return ValueTask.FromResult(ProbeOutcome.Broken);
        }
    }

    /// <summary>
    /// A stale or failing sink warns (not wired) so a dead third-party host cannot take the module down; it is broken only when it is the
    /// only enabled sink (doc 77 section 17).
    /// </summary>
    private static async ValueTask<ProbeOutcome> SinksFreshAsync(IServiceProvider sp, CancellationToken ct)
    {
        var options = sp.GetRequiredService<IStatusOptionsProvider>().Current;
        if (!options.Enabled)
        {
            return ProbeOutcome.NotWired;
        }

        var enabled = sp.GetServices<IStatusSink>().Where(s => options.EnabledSinks.Contains(s.Id)).ToList();
        if (enabled.Count == 0)
        {
            return ProbeOutcome.NotWired;
        }

        var store = sp.GetRequiredService<IStatusSnapshotStore>();
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();
        var stale = 0;
        foreach (var sink in enabled)
        {
            var state = await store.GetSinkStateAsync(sink.Id, ct).ConfigureAwait(false);
            if (state?.LastSuccessAt is not { } at || now - at > TimeSpan.FromSeconds(options.ValidForSeconds))
            {
                stale++;
            }
        }

        return stale == 0 ? ProbeOutcome.Ok : enabled.Count == 1 ? ProbeOutcome.Broken : ProbeOutcome.NotWired;
    }
}
