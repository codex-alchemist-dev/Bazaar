using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.ToolHooks;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.OriginSets;

/// <summary>The origin-set settings (doc 59 section 5, PROPOSED). Install scope.</summary>
public static class OriginSetSettings
{
    /// <summary><c>browser.origin_sets.mode</c>: off, shadow (default) or enforce. Setting enforce needs owner approval.</summary>
    public static readonly SettingKey<string> Mode = new(
        "browser.origin_sets.mode", "shadow", SettingScope.Install, SettingRole.Operator,
        "Browser origin-set check: off, shadow (record only) or enforce. off does not loosen the hard-taint refusal or the account rules.",
        validate: v => v is "off" or "shadow" or "enforce" ? null : $"'browser.origin_sets.mode' must be off, shadow or enforce; got '{v}'.",
        requiresApprovalFor: v => v == "enforce");

    /// <summary><c>browser.origin_sets.account_cross_origin_write</c>: ask (default) or refuse. Anonymous pool browsers always refuse. Loosening back to ask needs approval.</summary>
    public static readonly SettingKey<string> AccountCrossOriginWrite = new(
        "browser.origin_sets.account_cross_origin_write", "ask", SettingScope.Install, SettingRole.Operator,
        "What an account-profile browser does for a cross-origin write in enforce mode: ask (per-action approval) or refuse. Tighten only.",
        validate: v => v is "ask" or "refuse" ? null : $"'browser.origin_sets.account_cross_origin_write' must be ask or refuse; got '{v}'.",
        requiresApprovalFor: v => v == "ask");

    /// <summary>Every key of this module.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [Mode, AccountCrossOriginWrite];

    internal static OriginSetMode? ParseMode(string? w) => w switch { "off" => OriginSetMode.Off, "shadow" => OriginSetMode.Shadow, "enforce" => OriginSetMode.Enforce, _ => null };
}

/// <summary>The module's contribution to the settings registry.</summary>
public sealed class OriginSetSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => OriginSetSettings.All;
}

/// <summary>Reads the settings; a failed read keeps the last good values, else shadow and ask.</summary>
public sealed class SettingStoreOriginSetOptionsSource(ISettingStore store) : IOriginSetOptionsSource
{
    private volatile Pair _last = new(OriginSetMode.Shadow, AccountCrossOriginWrite.Ask);

    private sealed record Pair(OriginSetMode Mode, AccountCrossOriginWrite Account);

    /// <inheritdoc />
    public async ValueTask<(OriginSetMode Mode, AccountCrossOriginWrite Account)> GetAsync(CancellationToken cancellationToken)
    {
        try
        {
            var mode = OriginSetSettings.ParseMode(await store.GetAsync(OriginSetSettings.Mode, cancellationToken: cancellationToken).ConfigureAwait(false));
            var account = await store.GetAsync(OriginSetSettings.AccountCrossOriginWrite, cancellationToken: cancellationToken).ConfigureAwait(false) == "refuse"
                ? AccountCrossOriginWrite.Refuse
                : AccountCrossOriginWrite.Ask;
            if (mode is { } m)
            {
                _last = new Pair(m, account);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Keep the last good values.
        }

        var last = _last;
        return (last.Mode, last.Account);
    }
}

/// <summary>Fixed options, for installs with no settings store and for tests.</summary>
public sealed class StaticOriginSetOptionsSource(OriginSetMode mode, AccountCrossOriginWrite account = AccountCrossOriginWrite.Ask) : IOriginSetOptionsSource
{
    /// <inheritdoc />
    public ValueTask<(OriginSetMode Mode, AccountCrossOriginWrite Account)> GetAsync(CancellationToken cancellationToken) => ValueTask.FromResult((mode, account));
}

/// <summary>Writes each finding to the audit log (domains only) and counts it. With no audit log it only counts.</summary>
public sealed class AuditOriginSetViolationSink(IAuditLog? audit, TimeProvider time) : IOriginSetViolationSink
{
    private readonly ConcurrentDictionary<string, long> _byDomain = new(StringComparer.Ordinal);

    /// <summary>Findings since start.</summary>
    public long Total => _byDomain.Values.Sum();

    /// <inheritdoc />
    public async ValueTask RecordAsync(OriginSetViolation violation, CancellationToken cancellationToken)
    {
        _byDomain.AddOrUpdate(violation.WriteDomain, 1, static (_, n) => n + 1);
        if (audit is null)
        {
            return;
        }

        var payload = new JsonObject
        {
            ["agent_id"] = violation.AgentId,
            ["session_id"] = violation.SessionId.ToString("D"),
            ["browser_session"] = violation.BrowserSession,
            ["write_domain"] = violation.WriteDomain,
            ["read_domains"] = new JsonArray(violation.UnrelatedReadDomains.Select(d => (JsonNode)JsonValue.Create(d)!).ToArray()),
            ["mode"] = violation.Mode.ToString().ToLowerInvariant(),
            ["profile"] = violation.Profile.ToString().ToLowerInvariant(),
        };
        await audit.AppendAsync(new AuditEntry(time.GetUtcNow(), $"agent:{violation.AgentId}", "originsets.violation", payload.ToJsonString()), cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Composition for the origin-set hook.</summary>
public static class OriginSetsModule
{
    /// <summary>Registers the hook in both stages (read recording after a call, write check before it), the store, the settings and the finding sink.</summary>
    public static IServiceCollection AddBazaarOriginSets(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ISettingContribution, OriginSetSettingContribution>();
        services.TryAddSingleton<IOriginSetStore, LiveSessionOriginSetStore>();
        services.TryAddSingleton<IRegistrableDomainResolver, SimpleRegistrableDomainResolver>();
        services.TryAddSingleton<IOriginSetOptionsSource>(sp =>
            sp.GetService<ISettingStore>() is { } store ? new SettingStoreOriginSetOptionsSource(store) : new StaticOriginSetOptionsSource(OriginSetMode.Shadow));
        services.TryAddSingleton<AuditOriginSetViolationSink>(sp => new AuditOriginSetViolationSink(sp.GetService<IAuditLog>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IOriginSetViolationSink>(sp => sp.GetRequiredService<AuditOriginSetViolationSink>());
        services.TryAddSingleton(sp => new OriginSetHook(
            sp.GetServices<IBrowserToolClassifier>(), sp.GetRequiredService<IOriginSetStore>(), sp.GetRequiredService<IRegistrableDomainResolver>(),
            sp.GetRequiredService<IOriginSetOptionsSource>(), sp.GetRequiredService<IOriginSetViolationSink>()));
        // The write-set feed fails closed without its three ports: no audit source, tier source or egress check means no site is ever added.
        services.TryAddSingleton(new WriteAuditOptions());
        services.TryAddSingleton<IWriteSetFeed>(sp => new AuditedWriteSetFeed(
            sp.GetRequiredService<IOriginSetStore>(), sp.GetRequiredService<IRegistrableDomainResolver>(),
            sp.GetService<ISiteWriteAuditSource>(), sp.GetService<IAgentTierSource>(), sp.GetService<IEgressAllowlistCheck>(),
            sp.GetRequiredService<WriteAuditOptions>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IPreToolHook>(sp => sp.GetRequiredService<OriginSetHook>());
        services.AddSingleton<IPostToolHook>(sp => sp.GetRequiredService<OriginSetHook>());
        return services;
    }
}

/// <summary>The browser origin sets (doc 59 section 5, PROPOSED). Shadow by default.</summary>
public sealed class OriginSetsComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "origin-sets",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        // The hook runs in the tool-hook chain; the browser module registers the classifier that says which calls are browser actions.
        SoftDependsOn: ["tool-hooks", "security", "settings", "audit", "browser"],
        Provides: ["feature:origin-sets"],
        Description: "Per-session read and write origin sets for browser tools, checked by a platform hook in the tool-hook chain. Shadow mode by default.",
        Tags: ["browser", "security", "tools"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarOriginSets();
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Resolves<OriginSetHook>("originsets.hook"),
            ModuleProbe.Of("originsets.write_audit", p => p.GetService<ISiteWriteAuditSource>() is not null && p.GetService<IAgentTierSource>() is not null && p.GetService<IEgressAllowlistCheck>() is not null ? ProbeOutcome.Ok : ProbeOutcome.NotWired),
            ModuleProbe.Of("originsets.classifiers", p => p.GetServices<IBrowserToolClassifier>().Any() ? ProbeOutcome.Ok : ProbeOutcome.NotWired));
    }
}
