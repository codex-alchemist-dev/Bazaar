namespace Bazaar.Server.HardwareProbe;

/// <summary>
/// Tiers a profile from a <see cref="TierTable"/> (doc 74 section 5.3). A missing fact yields <see cref="HardwareTier.Floor"/>, never a
/// guess. An override pins an axis; it changes advice and defaults only and is never needed to raise a ledger capacity.
/// </summary>
public sealed class TableTierSource(TierTable table) : IHardwareTierSource
{
    private const double _bytesPerGb = 1024d * 1024 * 1024;

    /// <inheritdoc />
    public int TableVersion => table.Version;

    /// <inheritdoc />
    public string Calibration => table.Calibration;

    /// <inheritdoc />
    public TierAssessment Evaluate(HardwareProfile profile, IReadOnlyDictionary<HardwareAxis, HardwareTier> pins)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(pins);

        var axes = new List<AxisTier>();
        foreach (var axis in Enum.GetValues<HardwareAxis>())
        {
            if (pins.TryGetValue(axis, out var pinned))
            {
                axes.Add(new AxisTier(axis, pinned, true, "operator override"));
                continue;
            }

            var value = Metric(profile, axis);
            axes.Add(value is null
                ? new AxisTier(axis, HardwareTier.Floor, false, "no facts for this axis")
                : new AxisTier(axis, table.Axes[axis].TierOf(value.Value), false, $"{table.Axes[axis].Metric}={value.Value:0.##}"));
        }

        return new TierAssessment(profile.DeviceId, profile.Version, table.Version, table.Calibration, table.Calibrated, profile.DeviceClass, axes);
    }

    /// <summary>The metric value of an axis, or null when the profile lacks the facts.</summary>
    private double? Metric(HardwareProfile p, HardwareAxis axis) => axis switch
    {
        HardwareAxis.Compute => Sum(p, FacetKind.Cpu, HardwareFacts.LogicalThreads),
        HardwareAxis.Memory => Gb(Sum(p, FacetKind.Memory, HardwareFacts.TotalBytes)),
        HardwareAxis.Graphics => Gb(Max(p, FacetKind.Gpu, HardwareFacts.VramBytes)),
        HardwareAxis.Accelerator => Accelerator(p),
        HardwareAxis.Storage => Gb(Max(p, FacetKind.Disk, HardwareFacts.TotalBytes)),
        HardwareAxis.Virtualization => VmPairs(p),
        _ => null,
    };

    private double? Accelerator(HardwareProfile p)
    {
        var gpu = Gb(Max(p, FacetKind.Gpu, HardwareFacts.VramBytes));
        var npu = p.Devices(FacetKind.Npu).Any(d => p.IsTrue(d, HardwareFacts.Present)) ? table.NpuEquivalentGb : (double?)null;
        return gpu is null ? npu : npu is null ? gpu : Math.Max(gpu.Value, npu.Value);
    }

    private double? VmPairs(HardwareProfile p)
    {
        var usable = p.Get(HardwareFacts.VirtualizationKey, HardwareFacts.Usable);
        var ram = Gb(Sum(p, FacetKind.Memory, HardwareFacts.TotalBytes));
        if (usable is null || ram is null)
        {
            return null;
        }

        if (usable != "true")
        {
            return 0;
        }

        var pairs = Math.Floor((ram.Value * 1024 - table.VmHostReserveMb) / table.VmPairMb);
        return Math.Max(0, pairs);
    }

    private static double? Gb(double? bytes) => bytes / _bytesPerGb;

    private static double? Sum(HardwareProfile p, FacetKind kind, string attribute)
    {
        double? total = null;
        foreach (var d in p.Devices(kind))
        {
            if (p.GetLong(d, attribute) is { } v)
            {
                total = (total ?? 0) + v;
            }
        }

        return total;
    }

    private static double? Max(HardwareProfile p, FacetKind kind, string attribute)
    {
        double? best = null;
        foreach (var d in p.Devices(kind))
        {
            if (p.GetLong(d, attribute) is { } v)
            {
                best = Math.Max(best ?? 0, v);
            }
        }

        return best;
    }
}
