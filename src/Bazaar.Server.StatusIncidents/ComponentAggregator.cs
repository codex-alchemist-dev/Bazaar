using Bazaar.Server.StatusIncidents.Abstractions;

namespace Bazaar.Server.StatusIncidents;

/// <summary>The public status of one component after aggregation. <paramref name="Reason"/> is a fixed public phrase or null.</summary>
public sealed record AggregatedComponent(StatusComponent Component, ComponentState State, string? Reason);

/// <summary>
/// Turns source signals, manual overrides and maintenance windows into the public component states (doc 77 sections 8.1 and 8.2).
/// A component takes the worst state of its sources; <see cref="SignalState.Unknown"/> and a source with no signal show as degraded with
/// the reason "status unknown", never operational. A source kind <c>kodo-category</c> is ignored when no <see cref="IPublicStatusSource"/>
/// is bound, so the module runs on manual status alone. A manual override wins until it expires; a published maintenance window wins over
/// signals. Each tick appends one sample per component for the uptime figure.
/// </summary>
public sealed class ComponentAggregator(
    IStatusComponentStore components,
    IStatusIncidentStore incidents,
    IStatusOptionsProvider options,
    TimeProvider clock,
    IPublicStatusSource? signals = null)
{
    public const string UnknownReason = "status unknown";
    public const string OverrideReason = "manual status";
    public const string MaintenanceReason = "scheduled maintenance";

    private readonly Dictionary<string, DampedComponentState> _damped = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>Evaluates every enabled component now, records the samples and returns the public view in sort order.</summary>
    public async ValueTask<IReadOnlyList<AggregatedComponent>> EvaluateAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var opts = options.Current;
        var all = await components.ListComponentsAsync(ct).ConfigureAwait(false);
        var sources = await components.ListSourcesAsync(ct).ConfigureAwait(false);
        var overrides = await components.ListOverridesAsync(ct).ConfigureAwait(false);
        var windows = (await incidents.ListMaintenanceAsync(ct).ConfigureAwait(false))
            .Where(m => m.State == MaintenanceState.Published && m.StartsAt <= now && now < m.EndsAt)
            .ToList();
        var observed = signals is null ? [] : await signals.ReadSignalsAsync(ct).ConfigureAwait(false);

        var result = new List<AggregatedComponent>();
        foreach (var component in all.Where(c => c.Enabled))
        {
            var (state, reason) = EvaluateOne(component, sources, overrides, windows, observed, opts, now);
            result.Add(new AggregatedComponent(component, state, reason));
            await components.AppendSampleAsync(
                new ComponentSample(component.Id, new DateTimeOffset(now.UtcDateTime.Ticks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute, TimeSpan.Zero), state),
                ct).ConfigureAwait(false);
        }

        return result;
    }

    private (ComponentState State, string? Reason) EvaluateOne(
        StatusComponent component,
        IReadOnlyList<ComponentSource> sources,
        IReadOnlyList<ComponentOverride> overrides,
        List<StatusMaintenance> windows,
        IReadOnlyList<ComponentSignal> observed,
        StatusIncidentsOptions opts,
        DateTimeOffset now)
    {
        var pinned = overrides
            .Where(o => o.ComponentId == component.Id && o.ExpiresAt > now)
            .OrderByDescending(o => o.CreatedAt)
            .FirstOrDefault();
        if (pinned is not null)
        {
            return (pinned.State, OverrideReason);
        }

        if (windows.Any(w => w.ComponentIds.Contains(component.Id, StringComparer.Ordinal)))
        {
            return (ComponentState.Maintenance, MaintenanceReason);
        }

        var raw = ComponentState.Operational;
        var unknown = false;
        if (opts.ComponentAuto)
        {
            foreach (var source in sources.Where(s => s.ComponentId == component.Id))
            {
                if (source.SourceKind == ComponentSourceKinds.KodoCategory && signals is null)
                {
                    continue;
                }

                var signal = observed.FirstOrDefault(o => o.SourceKind == source.SourceKind && o.SourceRef == source.SourceRef);
                var mapped = signal?.State switch
                {
                    SignalState.Operational => ComponentState.Operational,
                    SignalState.Degraded => ComponentState.Degraded,
                    SignalState.Outage => ComponentState.Outage,
                    _ => ComponentState.Degraded,
                };
                unknown |= signal is null || signal.State == SignalState.Unknown;
                if (DampedComponentState.Rank(mapped) > DampedComponentState.Rank(raw))
                {
                    raw = mapped;
                }
            }
        }

        DampedComponentState damped;
        lock (_gate)
        {
            if (!_damped.TryGetValue(component.Id, out damped!))
            {
                damped = _damped[component.Id] = new DampedComponentState();
            }
        }

        var state = damped.Tick(
            raw,
            now,
            TimeSpan.FromMinutes(opts.DampingDegradedMinutes),
            TimeSpan.FromMinutes(opts.DampingOutageMinutes),
            TimeSpan.FromMinutes(opts.RecoverMinutes));
        return (state, unknown && state != ComponentState.Operational ? UnknownReason : null);
    }
}
