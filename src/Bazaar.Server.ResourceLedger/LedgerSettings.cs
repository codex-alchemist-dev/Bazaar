using System.Text.Json;
using Cdax.Settings;

namespace Bazaar.Server.ResourceLedger;

/// <summary>
/// The <c>ledger.*</c>, <c>diag.*</c> and <c>capability.*</c> setting keys (doc 74 section 6.6). All install scope and operator-changed,
/// each with the safe default for something the design left open (CLAUDE.md configurability rule). Settings may tighten freely; they
/// never raise a capacity above the measured total and never lift an overcommit above its floor. Overcommit above the shipped ceiling
/// needs owner approval because it changes agent behaviour under load.
/// </summary>
public static class LedgerSettings
{
    /// <summary>The shipped VCPU overcommit, and the ceiling an operator can set without owner approval.</summary>
    public const decimal DefaultVcpuOvercommit = 2.0m;

    /// <summary>Seconds a lease lives without a refresh.</summary>
    public static readonly SettingKey<int> LeaseTtlSeconds = new(
        "ledger.lease_ttl_seconds", 120, SettingScope.Install, SettingRole.Operator,
        "Seconds a resource lease lives without a refresh. Holders refresh at one third of it. The default is a reasoned placeholder, not measured.",
        validate: v => v is < 5 or > 86400 ? "must be 5 to 86400." : null);

    /// <summary>Seconds restart-unconfirmed leases keep holding capacity.</summary>
    public static readonly SettingKey<int> ReconcileGraceSeconds = new(
        "ledger.reconcile_grace_seconds", 120, SettingScope.Install, SettingRole.Operator,
        "Seconds after a server restart that unconfirmed leases keep holding capacity while their holders re-confirm them.",
        validate: v => v is < 5 or > 86400 ? "must be 5 to 86400." : null);

    /// <summary>Most leases one sweep pass may expire.</summary>
    public static readonly SettingKey<int> MaxExpireBurst = new(
        "ledger.max_expire_burst", 5, SettingScope.Install, SettingRole.Operator,
        "Most leases one sweep may expire. A larger lapse is treated as a clock fault: none expire and a finding is raised.",
        validate: v => v is < 1 or > 10000 ? "must be 1 to 10000." : null);

    /// <summary>Whether a request may wait for capacity.</summary>
    public static readonly SettingKey<bool> QueueEnabled = new(
        "ledger.queue_enabled", false, SettingScope.Install, SettingRole.Operator,
        "Allow reserve requests to wait in a queue. Off because the fairness policy between agents, owner requests and background work is not decided.");

    /// <summary>JSON map pinning pool ceilings, as <c>kind|deviceKey</c> to units.</summary>
    public static readonly SettingKey<string> StaticCapacity = new(
        "ledger.static_capacity", string.Empty, SettingScope.Install, SettingRole.Operator,
        "JSON map of pool ceilings, for example {\"vram_mb|gpu:pci:10de:2786\": 8192}. Pins ceilings when no hardware profile exists; once a profile exists it can only lower a measured capacity.",
        validate: v => ParseStaticCapacity(v).Error);

    /// <summary>Overcommit multiplier for VM processors.</summary>
    public static readonly SettingKey<decimal> VcpuOvercommit = new(
        "ledger.overcommit.vcpu", DefaultVcpuOvercommit, SettingScope.Install, SettingRole.Operator,
        "How many VM processors may be leased per logical thread. 2.0 is a starting value, not measured. Raising it above 2.0 needs owner approval.",
        ApprovalTier.Tier2,
        validate: v => v is < 1.0m or > 16.0m ? "must be 1.0 to 16.0." : null,
        requiresApprovalFor: v => v > DefaultVcpuOvercommit);

    /// <summary>Hours between capability checks. 0 turns the periodic job off, never the start check.</summary>
    public static readonly SettingKey<int> CapabilityCheckIntervalHours = new(
        "capability.check_interval_hours", 6, SettingScope.Install, SettingRole.Operator,
        "Hours between capability drift checks. 0 turns the periodic job off; the check at start still runs.",
        validate: v => v is < 0 or > 8760 ? "must be 0 to 8760." : null);

    /// <summary>The start check is always on.</summary>
    public static readonly SettingKey<bool> CapabilityCheckOnStart = new(
        "capability.check_on_start", true, SettingScope.Install, SettingRole.Operator,
        "Run the capability drift checks at server start. Not loosenable: it stays on.",
        validate: v => v ? null : "must stay true: the start check is not loosenable.");

    /// <summary>Samples kept per operation.</summary>
    public static readonly SettingKey<int> DiagWindowSize = new(
        "diag.window_size", 64, SettingScope.Install, SettingRole.Operator,
        "Samples kept per operation. The class is decided on their median, so one cold start cannot reclassify an operation.",
        validate: v => v is < 5 or > 4096 ? "must be 5 to 4096." : null);

    /// <summary>Fewest samples before a class is decided.</summary>
    public static readonly SettingKey<int> DiagMinSamples = new(
        "diag.min_samples", 5, SettingScope.Install, SettingRole.Operator,
        "Fewest samples before an operation is classified. Below it the class is Indeterminate, never a guess.",
        validate: v => v is < 1 or > 4096 ? "must be 1 to 4096." : null);

    /// <summary>CPU share of wall time at or above which an operation is CPU-bound.</summary>
    public static readonly SettingKey<decimal> DiagCpuBoundRatio = new(
        "diag.cpu_bound_ratio", 0.75m, SettingScope.Install, SettingRole.Operator,
        "CPU time over wall time at or above which an operation is CPU-bound.",
        validate: v => v is <= 0m or > 1.0m ? "must be above 0 and at most 1." : null);

    /// <summary>Waiting share of wall time at or above which an operation is IO- or network-bound.</summary>
    public static readonly SettingKey<decimal> DiagWaitingRatio = new(
        "diag.waiting_ratio", 0.35m, SettingScope.Install, SettingRole.Operator,
        "Share of wall time spent waiting (one minus CPU over wall) at or above which an operation is IO- or network-bound.",
        validate: v => v is <= 0m or > 1.0m ? "must be above 0 and at most 1." : null);

    /// <summary>Wall time above which waiting is network rather than local IO.</summary>
    public static readonly SettingKey<int> DiagNetworkLatencyMs = new(
        "diag.network_latency_ms", 250, SettingScope.Install, SettingRole.Operator,
        "Median wall time in milliseconds at or above which a waiting operation is classed network-bound rather than IO-bound.",
        validate: v => v is < 1 or > 600000 ? "must be 1 to 600000." : null);

    /// <summary>Memory growth at or above which an operation is memory-bound.</summary>
    public static readonly SettingKey<int> DiagMemoryBoundRssMb = new(
        "diag.memory_bound_rss_mb", 256, SettingScope.Install, SettingRole.Operator,
        "Median memory growth in MB at or above which an operation is memory-bound.",
        validate: v => v is < 1 or > 1048576 ? "must be 1 to 1048576." : null);

    /// <summary>Extra headroom per kind, on top of the default rule. Zero keeps the default.</summary>
    public static IReadOnlyList<SettingKey<int>> Headroom { get; } = [.. Enum.GetValues<ResourceKind>().Select(HeadroomKey)];

    /// <summary>Every key of this module.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } =
    [
        LeaseTtlSeconds, ReconcileGraceSeconds, MaxExpireBurst, QueueEnabled, StaticCapacity, VcpuOvercommit,
        CapabilityCheckIntervalHours, CapabilityCheckOnStart,
        DiagWindowSize, DiagMinSamples, DiagCpuBoundRatio, DiagWaitingRatio, DiagNetworkLatencyMs, DiagMemoryBoundRssMb,
        .. Headroom,
    ];

    /// <summary>The headroom key name of a kind.</summary>
    public static string HeadroomName(ResourceKind kind) => "ledger.headroom." + PoolId.KindName(kind);

    /// <summary>The headroom key of a kind.</summary>
    public static SettingKey<int> HeadroomKeyOf(ResourceKind kind) => Headroom[(int)kind];

    /// <summary>
    /// Parses <c>ledger.static_capacity</c>: empty is no pins, otherwise a JSON object of <c>kind|deviceKey</c> to a whole number of
    /// units, zero or more. Returns the pins or the reason it is invalid.
    /// </summary>
    public static (IReadOnlyDictionary<PoolId, long> Pins, string? Error) ParseStaticCapacity(string json)
    {
        var pins = new Dictionary<PoolId, long>();
        if (string.IsNullOrWhiteSpace(json))
        {
            return (pins, null);
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (pins, "must be a JSON object of \"kind|deviceKey\": units.");
            }

            foreach (var p in doc.RootElement.EnumerateObject())
            {
                var bar = p.Name.IndexOf('|', StringComparison.Ordinal);
                var kind = bar > 0 ? PoolId.ParseKind(p.Name[..bar]) : null;
                if (kind is null || bar == p.Name.Length - 1)
                {
                    return (pins, $"'{p.Name}' must be kind|deviceKey with kind one of vram_mb, ram_mb, vcpu, vm_slot, npu_session, disk_mb.");
                }

                if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetInt64(out var units) || units < 0)
                {
                    return (pins, $"'{p.Name}' must be a whole number of units, zero or more.");
                }

                pins[new PoolId(kind.Value, p.Name[(bar + 1)..])] = units;
            }

            return (pins, null);
        }
        catch (JsonException)
        {
            return (pins, "must be valid JSON.");
        }
    }

    private static SettingKey<int> HeadroomKey(ResourceKind kind) => new(
        HeadroomName(kind), 0, SettingScope.Install, SettingRole.Operator,
        $"Extra {PoolId.KindName(kind)} held back on every pool of this kind, on top of the default headroom rule. Zero keeps the default; it can only reduce capacity.",
        validate: v => v is < 0 or > 100_000_000 ? "must be 0 to 100000000." : null);
}
