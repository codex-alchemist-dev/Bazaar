using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.ToolHooks;
using Cdax.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.ValueLabels;

/// <summary>Writes each finding to the audit log (paths only) and counts it by tool. With no audit log it only counts.</summary>
public sealed class AuditValueLabelViolationSink(IAuditLog? audit, TimeProvider time) : IValueLabelViolationSink
{
    private readonly ConcurrentDictionary<string, long> _byTool = new(StringComparer.Ordinal);

    /// <summary>Findings per tool since start.</summary>
    public IReadOnlyDictionary<string, long> CountsByTool => _byTool;

    /// <summary>Findings since start.</summary>
    public long Total => _byTool.Values.Sum();

    /// <inheritdoc />
    public async ValueTask RecordAsync(ValueLabelViolation violation, CancellationToken cancellationToken)
    {
        _byTool.AddOrUpdate(violation.Tool, 1, static (_, n) => n + 1);
        if (audit is null)
        {
            return;
        }

        var payload = new JsonObject
        {
            ["agent_id"] = violation.AgentId,
            ["session_id"] = violation.SessionId.ToString("D"),
            ["tool"] = violation.Tool,
            ["paths"] = new JsonArray(violation.Paths.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray()),
            ["mode"] = violation.Mode.ToString().ToLowerInvariant(),
            ["kind"] = violation.Kind.ToString().ToLowerInvariant(),
        };
        await audit.AppendAsync(new AuditEntry(time.GetUtcNow(), $"agent:{violation.AgentId}", "valuelabels.violation", payload.ToJsonString()), cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Composition for the value-label hook (doc 15 "Value labels").</summary>
public static class ValueLabelsModule
{
    /// <summary>Registers the hook (Platform tier of the tool-hook chain), the setting and the finding sink. Missing parts degrade: no settings store means shadow.</summary>
    public static IServiceCollection AddBazaarValueLabels(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ISettingContribution, ValueLabelSettingContribution>();
        services.TryAddSingleton<IValueLabelModeSource>(sp =>
            sp.GetService<ISettingStore>() is { } store ? new SettingStoreValueLabelModeSource(store) : new StaticValueLabelModeSource(ValueLabelMode.Shadow));
        services.TryAddSingleton<AuditValueLabelViolationSink>(sp => new AuditValueLabelViolationSink(
            sp.GetService<Bazaar.Server.Security.Audit.IAuditLog>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IValueLabelViolationSink>(sp => sp.GetRequiredService<AuditValueLabelViolationSink>());
        services.AddSingleton<IPreToolHook>(sp => new ValueLabelSinkHook(
            sp.GetServices<IValueLabelResolver>(),
            sp.GetServices<SinkSpec>(),
            sp.GetRequiredService<IValueLabelModeSource>(),
            sp.GetRequiredService<IValueLabelViolationSink>(),
            sp.GetServices<IToolDestinationResolver>()));
        return services;
    }
}
