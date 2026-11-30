using Bazaar.Server.HardwareProbe;

namespace Bazaar.Server.ResourceLedger;

/// <summary>What the planner needs besides the profile: the operator's settings (doc 74 section 6.6).</summary>
public sealed record CapacityInputs
{
    /// <summary>Overcommit for VM processors.</summary>
    public decimal VcpuOvercommit { get; init; } = LedgerSettings.DefaultVcpuOvercommit;

    /// <summary>Extra units held back per kind, on top of the default headroom rule.</summary>
    public IReadOnlyDictionary<ResourceKind, long> ExtraHeadroom { get; init; } = new Dictionary<ResourceKind, long>();

    /// <summary>Operator pins from <c>ledger.static_capacity</c>.</summary>
    public IReadOnlyDictionary<PoolId, long> Pins { get; init; } = new Dictionary<PoolId, long>();
}

/// <summary>
/// Turns a hardware profile into pool capacities (doc 74 section 6.2). Headroom: 10 percent of VRAM and at least 512 MB; 4096 MB of
/// RAM; two logical threads. A missing fact makes no pool, so the pool is unknown and a reserve against it fails closed. A pin can
/// only lower a measured capacity; with no measurement it sets the pool (an operator who knows better than an absent probe).
/// </summary>
public static class CapacityPlanner
{
    /// <summary>Smallest VRAM headroom in MB.</summary>
    public const long MinVramHeadroomMb = 512;

    /// <summary>RAM held back for the host, in MB.</summary>
    public const long RamHeadroomMb = 4096;

    /// <summary>Logical threads held back for the host.</summary>
    public const long VcpuHeadroom = 2;

    /// <summary>Computes the capacities. A null profile yields only the pins.</summary>
    public static IReadOnlyList<PoolCapacity> Plan(HardwareProfile? profile, CapacityInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var result = new Dictionary<PoolId, PoolCapacity>();
        var source = profile is null ? "static" : "profile:" + profile.Version;

        if (profile is not null)
        {
            foreach (var gpu in profile.Devices(FacetKind.Gpu))
            {
                var bytes = profile.GetLong(gpu, HardwareFacts.VramBytes);
                if (bytes is null || bytes <= 0 || !profile.IsTrue(gpu, HardwareFacts.Discrete))
                {
                    continue;
                }

                var mb = bytes.Value / (1024 * 1024);
                var headroom = Math.Max(MinVramHeadroomMb, mb / 10) + Extra(inputs, ResourceKind.VramMb);
                Add(result, new PoolId(ResourceKind.VramMb, gpu), mb, headroom, 1.0m, source);
            }

            var ram = profile.GetLong(HardwareFacts.MemoryKey, HardwareFacts.TotalBytes);
            if (ram is > 0)
            {
                Add(result, new PoolId(ResourceKind.RamMb, HardwareFacts.MemoryKey), ram.Value / (1024 * 1024), RamHeadroomMb + Extra(inputs, ResourceKind.RamMb), 1.0m, source);
            }

            var threads = profile.GetLong(HardwareFacts.CpuKey, HardwareFacts.LogicalThreads);
            if (threads is > 0)
            {
                Add(result, new PoolId(ResourceKind.VCpu, HardwareFacts.CpuKey), threads.Value, VcpuHeadroom + Extra(inputs, ResourceKind.VCpu), Math.Max(1.0m, inputs.VcpuOvercommit), source);
            }

            foreach (var npu in profile.Devices(FacetKind.Npu))
            {
                Add(result, new PoolId(ResourceKind.NpuSession, npu), 1, 0, 1.0m, source);
            }
        }

        foreach (var (pool, units) in inputs.Pins)
        {
            if (result.TryGetValue(pool, out var measured))
            {
                if (units < measured.CapacityUnits)
                {
                    result[pool] = measured with { CapacityUnits = units, Source = "static" };
                }
            }
            else
            {
                result[pool] = new PoolCapacity(pool, units, 0, pool.Kind == ResourceKind.VCpu ? Math.Max(1.0m, inputs.VcpuOvercommit) : 1.0m, "static");
            }
        }

        return [.. result.Values.OrderBy(c => c.Pool.Kind).ThenBy(c => c.Pool.DeviceKey, StringComparer.Ordinal)];
    }

    private static long Extra(CapacityInputs inputs, ResourceKind kind) =>
        inputs.ExtraHeadroom.TryGetValue(kind, out var v) && v > 0 ? v : 0;

    private static void Add(Dictionary<PoolId, PoolCapacity> into, PoolId pool, long total, long headroom, decimal overcommit, string source) =>
        into[pool] = new PoolCapacity(pool, Math.Max(0, total - headroom), headroom, overcommit, source);
}
