using System.Diagnostics.CodeAnalysis;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Settings;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.HardwareProbe;

/// <summary>Tunables that are not operator settings.</summary>
public sealed class HardwareProbeOptions
{
    /// <summary>Hard timeout for one provider (doc 74 section 5.5). A provider that overruns contributes a note and no facts.</summary>
    public TimeSpan ProviderTimeout { get; set; } = TimeSpan.FromSeconds(60);
}

/// <summary>The result of one probe run.</summary>
public sealed record ProbeRun(HardwareProfile Profile, TierAssessment Tiers, IReadOnlyList<DriftEvent> Drift);

/// <summary>
/// Runs the facet providers, merges their claims, tiers the profile, stores it, diffs it against the previous one and publishes the
/// drift (doc 74 sections 5 and 8). It implements <see cref="IHardwareProfileReader"/>, so the resource ledger reads the profile and
/// never probes. Every state change carries a <see cref="Principal"/>: the scheduled job is <c>system:hardware-probe</c>.
/// </summary>
public sealed class HardwareProbeService(
    IEnumerable<IHardwareFacetProvider> providers,
    IHardwareProfileStore store,
    IHardwareTierSource tiers,
    IEnumerable<IDriftEventPublisher> publishers,
    HardwareProbeOptions options,
    IAuditLog? audit = null,
    ISettingStore? settings = null,
    IDriftHintSource? hints = null,
    TimeProvider? clock = null,
    ILogger<HardwareProbeService>? logger = null) : IHardwareProfileReader, IDisposable
{
    private static readonly Principal _scheduler = Principal.System("hardware-probe");

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly HardwareAudit _audit = new(audit, clock ?? TimeProvider.System);
    private readonly SemaphoreSlim _probeGate = new(1, 1);

    /// <summary>The principal of the scheduled and start-up probes.</summary>
    public static Principal SchedulerPrincipal => _scheduler;

    /// <inheritdoc />
    public void Dispose() => _probeGate.Dispose();

    /// <inheritdoc />
    public Task<HardwareProfile?> CurrentAsync(string deviceId, CancellationToken ct) => store.LatestAsync(deviceId, ct);

    /// <summary>The tiers of a device from its latest profile, or null when there is none (consumers then use floor).</summary>
    public async Task<TierAssessment?> TiersAsync(string deviceId, CancellationToken ct)
    {
        var profile = await store.LatestAsync(deviceId, ct).ConfigureAwait(false);
        return profile is null ? null : tiers.Evaluate(profile, await OverridesAsync(deviceId, ct).ConfigureAwait(false));
    }

    /// <summary>
    /// Probes this host with every applicable provider and records the result. One probe runs at a time. A provider that throws or
    /// overruns is a note and no facts; it never fails the probe (doc 74 section 5.2).
    /// </summary>
    public async Task<ProbeRun> ProbeAsync(Principal actor, DeviceClass deviceClass, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await _probeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var context = new ProbeContext(IHardwareProfileReader.ServerDeviceId);
            var results = new List<(string ProviderId, FacetResult Result)>();
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var provider in providers.Where(p => p.Applicability == ProbeApplicability.Applicable).OrderBy(p => p.ProviderId, StringComparer.Ordinal))
            {
                var result = await RunProviderAsync(provider, context, ct).ConfigureAwait(false);
                results.Add((provider.ProviderId, result));
                counts[provider.ProviderId] = result.Claims.Count;
            }

            var merged = FacetMerger.Merge(results);
            var draft = new HardwareProfile(context.DeviceId, 0, _clock.GetUtcNow(), deviceClass, merged.Source, merged.Facts, merged.Notes);
            return await RecordAsync(actor, draft, counts, ct).ConfigureAwait(false);
        }
        finally
        {
            _probeGate.Release();
        }
    }

    /// <summary>A client's profile report (doc 74 section 5.6): versions it, tiers it and diffs it. Returns the tiers the client caches.</summary>
    public Task<ProbeRun> RecordClientProfileAsync(Principal actor, HardwareProfile reported, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(reported);
        return RecordAsync(actor, reported, new Dictionary<string, int>(), ct);
    }

    /// <summary>
    /// Audits a refused client profile upload (<see cref="HardwareAuditKinds.UploadDenied"/>): the caller, the device id the upload named and
    /// the device the connection is bound to (null when it has none), and a fixed denial code. Nothing from the profile body is kept. A
    /// failing audit never changes the refusal.
    /// </summary>
    public Task RecordUploadDeniedAsync(Principal actor, string? claimedDeviceId, string? boundDeviceId, string code, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentException.ThrowIfNullOrEmpty(code);
        return TryAuditAsync(actor, HardwareAuditKinds.UploadDenied, w =>
        {
            w.WriteString("claimed_device_id", claimedDeviceId);
            w.WriteString("bound_device_id", boundDeviceId);
            w.WriteString("reason", code);
        }, ct);
    }

    /// <summary>An owner or operator presses re-detect: audits the request, then probes.</summary>
    public async Task<ProbeRun> RequestRedetectAsync(Principal actor, DeviceClass deviceClass, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await _audit.WriteAsync(actor, HardwareAuditKinds.RedetectRequested, w => w.WriteString("device_id", IHardwareProfileReader.ServerDeviceId), ct).ConfigureAwait(false);
        return await ProbeAsync(actor, deviceClass, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Pins an axis tier (or clears the pin with null). The audit entry is written first, so an override that cannot be audited is not
    /// applied (doc 74 section 5.3). A pin never raises a ledger capacity: the ledger does not read tiers at all.
    /// </summary>
    public async Task SetTierOverrideAsync(Principal actor, string deviceId, HardwareAxis axis, HardwareTier? tier, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        var current = (await store.OverridesAsync(deviceId, ct).ConfigureAwait(false)).TryGetValue(axis, out var was) ? was.ToString() : "none";
        await _audit.WriteAsync(actor, HardwareAuditKinds.TierOverrideSet, w =>
        {
            w.WriteString("axis", axis.ToString().ToLowerInvariant());
            w.WriteString("device_id", deviceId);
            w.WriteString("from", current.ToLowerInvariant());
            w.WriteString("to", tier?.ToString().ToLowerInvariant() ?? "none");
        }, ct).ConfigureAwait(false);
        await store.SetOverrideAsync(deviceId, axis, tier, ct).ConfigureAwait(false);
    }

    /// <summary>Records a change of the report import consent. The paths themselves are never logged, only their count (doc 74 section 11).</summary>
    public Task RecordReportImportConsentAsync(Principal actor, bool enabled, int pathCount, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return _audit.WriteAsync(actor, HardwareAuditKinds.ReportImportConsent, w =>
        {
            w.WriteBoolean("enabled", enabled);
            w.WriteNumber("paths_count", pathCount);
        }, ct);
    }

    /// <summary>Acknowledges an open drift event.</summary>
    public Task<bool> AcknowledgeDriftAsync(Guid eventId, CancellationToken ct) => store.AcknowledgeAsync(eventId, ct);

    private async Task<ProbeRun> RecordAsync(Principal actor, HardwareProfile draft, IReadOnlyDictionary<string, int> counts, CancellationToken ct)
    {
        var previous = await store.LatestAsync(draft.DeviceId, ct).ConfigureAwait(false);
        var previousCounts = await store.ProviderFactsAsync(draft.DeviceId, ct).ConfigureAwait(false);
        var profile = draft with { Version = (previous?.Version ?? 0) + 1 };

        var hint = hints is null ? DriftHints.None : await hints.GetAsync(ct).ConfigureAwait(false);
        var drift = DriftDiffer.Diff(previous, profile, new DriftContext
        {
            PooledDevices = hint.PooledDevices,
            RefusedDrivers = hint.RefusedDrivers,
            VmBackendConfigured = hint.VmBackendConfigured,
            PreviousProviderFacts = previousCounts,
            CurrentProviderFacts = counts,
        }, profile.DetectedAt);

        await store.SaveAsync(profile, counts, ct).ConfigureAwait(false);
        var assessment = tiers.Evaluate(profile, await OverridesAsync(profile.DeviceId, ct).ConfigureAwait(false));

        await TryAuditAsync(actor, HardwareAuditKinds.ProfileRecorded, w =>
        {
            w.WriteString("device_id", profile.DeviceId);
            w.WriteNumber("version", profile.Version);
            w.WriteString("source", profile.Source);
            w.WriteString("tiers", string.Join(',', assessment.Axes.Select(a => $"{a.Axis.ToString().ToLowerInvariant()}={a.Tier.ToString().ToLowerInvariant()}")));
        }, ct).ConfigureAwait(false);

        var notify = await ReadAsync(HardwareSettings.DriftNotifySeverity, ct).ConfigureAwait(false);
        foreach (var e in drift)
        {
            await store.AddDriftAsync(e, ct).ConfigureAwait(false);
            await TryAuditAsync(actor, HardwareAuditKinds.DriftDetected, w =>
            {
                w.WriteString("kind", e.Kind.ToString());
                w.WriteString("subject", e.Subject);
                w.WriteString("severity", e.Severity.ToString().ToLowerInvariant());
                w.WriteString("fingerprint", e.Fingerprint);
            }, ct).ConfigureAwait(false);

            if (e.Severity >= notify)
            {
                await PublishAsync(e, ct).ConfigureAwait(false);
            }
        }

        return new ProbeRun(profile, assessment, drift);
    }

    private async Task<FacetResult> RunProviderAsync(IHardwareFacetProvider provider, ProbeContext context, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(options.ProviderTimeout);
        try
        {
            return await provider.ProbeAsync(context, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return FacetResult.Degraded("provider.timeout", provider.ProviderId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The exception text could carry driver strings; only the provider id is kept.
            if (logger is not null)
            {
                HardwareLog.ProviderFailed(logger, provider.ProviderId, ex.GetType().Name);
            }

            return FacetResult.Degraded("provider.failed", provider.ProviderId);
        }
    }

    private async Task<IReadOnlyDictionary<HardwareAxis, HardwareTier>> OverridesAsync(string deviceId, CancellationToken ct)
    {
        var result = new Dictionary<HardwareAxis, HardwareTier>(await store.OverridesAsync(deviceId, ct).ConfigureAwait(false));
        if (deviceId != IHardwareProfileReader.ServerDeviceId)
        {
            return result;
        }

        foreach (var axis in Enum.GetValues<HardwareAxis>())
        {
            if (result.ContainsKey(axis))
            {
                continue;
            }

            var pinned = await ReadAsync(HardwareSettings.OverrideKeyOf(axis), ct).ConfigureAwait(false);
            if (pinned != TierOverride.None)
            {
                result[axis] = (HardwareTier)((int)pinned - 1);
            }
        }

        return result;
    }

    private async Task<T> ReadAsync<T>(SettingKey<T> key, CancellationToken ct)
    {
        if (settings is null)
        {
            return key.Default;
        }

        try
        {
            return await settings.GetAsync(key, string.Empty, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidSettingValueException or InvalidOperationException)
        {
            return key.Default;
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A failing audit or sink must not fail a probe; the routine event is also stored.")]
    private async Task TryAuditAsync(Principal actor, string kind, Action<System.Text.Json.Utf8JsonWriter> fields, CancellationToken ct)
    {
        try
        {
            await _audit.WriteAsync(actor, kind, fields, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (logger is not null)
            {
                HardwareLog.AuditFailed(logger, ex.GetType().Name);
            }

        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "One failing sink must not stop the others or fail the probe.")]
    private async Task PublishAsync(DriftEvent e, CancellationToken ct)
    {
        foreach (var publisher in publishers)
        {
            try
            {
                await publisher.PublishAsync(e, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (logger is not null)
                {
                    HardwareLog.SinkFailed(logger, ex.GetType().Name);
                }
            }
        }
    }
}
