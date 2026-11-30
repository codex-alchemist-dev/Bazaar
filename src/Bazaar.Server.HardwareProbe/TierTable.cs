using System.Globalization;
using System.Text.Json;

namespace Bazaar.Server.HardwareProbe;

/// <summary>The tier table is malformed. The message names the problem and never quotes input content.</summary>
public sealed class TierTableException(string message) : Exception(message);

/// <summary>Thresholds for one axis: the minimum metric value for each tier above <see cref="HardwareTier.Floor"/>.</summary>
public sealed record AxisThresholds(string Metric, double Light, double Standard, double Heavy, double Max)
{
    /// <summary>The highest tier whose threshold the value meets.</summary>
    public HardwareTier TierOf(double value) =>
        value >= Max ? HardwareTier.Max
        : value >= Heavy ? HardwareTier.Heavy
        : value >= Standard ? HardwareTier.Standard
        : value >= Light ? HardwareTier.Light
        : HardwareTier.Floor;
}

/// <summary>
/// The tier table (doc 74 section 5.3): a versioned JSON document of thresholds per axis per tier with a <c>calibration</c> field,
/// <c>uncalibrated</c> or <c>bench:&lt;report id&gt;</c>. Calibrating is a new table version, not a code change. Validated on load.
/// </summary>
public sealed class TierTable
{
    /// <summary>The metric each axis is measured by. A table naming another metric for an axis is refused.</summary>
    internal static readonly IReadOnlyDictionary<HardwareAxis, string> Metrics = new Dictionary<HardwareAxis, string>
    {
        [HardwareAxis.Compute] = "logical_threads",
        [HardwareAxis.Memory] = "ram_gb",
        [HardwareAxis.Graphics] = "vram_gb",
        [HardwareAxis.Accelerator] = "accel_gb",
        [HardwareAxis.Storage] = "disk_gb",
        [HardwareAxis.Virtualization] = "vm_pairs",
    };

    private TierTable(int version, string calibration, double npuEquivalentGb, double vmPairMb, double vmHostReserveMb, IReadOnlyDictionary<HardwareAxis, AxisThresholds> axes)
    {
        Version = version;
        Calibration = calibration;
        NpuEquivalentGb = npuEquivalentGb;
        VmPairMb = vmPairMb;
        VmHostReserveMb = vmHostReserveMb;
        Axes = axes;
    }

    /// <summary>Table version, from 1.</summary>
    public int Version { get; }

    /// <summary><c>uncalibrated</c> or <c>bench:&lt;report id&gt;</c>.</summary>
    public string Calibration { get; }

    /// <summary>True when a benchmark run set the thresholds.</summary>
    public bool Calibrated => Calibration.StartsWith("bench:", StringComparison.Ordinal);

    /// <summary>What a present, usable NPU counts for on the accelerator axis, in GB of device memory.</summary>
    public double NpuEquivalentGb { get; }

    /// <summary>Memory one VM pair needs, in MB (doc 74 section 12.1, advisory input).</summary>
    public double VmPairMb { get; }

    /// <summary>Host memory kept back before counting VM pairs, in MB.</summary>
    public double VmHostReserveMb { get; }

    /// <summary>Thresholds per axis. Every axis is present.</summary>
    public IReadOnlyDictionary<HardwareAxis, AxisThresholds> Axes { get; }

    /// <summary>Loads the table shipped inside this assembly.</summary>
    public static TierTable LoadShipped()
    {
        using var stream = typeof(TierTable).Assembly.GetManifestResourceStream("Bazaar.Server.HardwareProbe.tier-table.json")
            ?? throw new TierTableException("The shipped tier table is missing from the assembly.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Parses and validates a table. Throws <see cref="TierTableException"/> for any problem.</summary>
    public static TierTable Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new TierTableException("The tier table is not valid JSON.");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new TierTableException("The tier table must be a JSON object.");
            }

            var version = ReadInt(root, "version");
            if (version < 1)
            {
                throw new TierTableException("The tier table version must be 1 or more.");
            }

            var calibration = root.TryGetProperty("calibration", out var cal) && cal.ValueKind == JsonValueKind.String ? cal.GetString()! : string.Empty;
            if (calibration != "uncalibrated" && !(calibration.StartsWith("bench:", StringComparison.Ordinal) && calibration.Length > "bench:".Length))
            {
                throw new TierTableException("The tier table calibration must be 'uncalibrated' or 'bench:<report id>'.");
            }

            var npu = ReadNumber(root, "npu_equivalent_gb", 0);
            var pair = ReadNumber(root, "vm_pair_mb", 1);
            var reserve = ReadNumber(root, "vm_host_reserve_mb", 0);

            if (!root.TryGetProperty("axes", out var axesElement) || axesElement.ValueKind != JsonValueKind.Object)
            {
                throw new TierTableException("The tier table has no 'axes' object.");
            }

            var axes = new Dictionary<HardwareAxis, AxisThresholds>();
            foreach (var axis in Enum.GetValues<HardwareAxis>())
            {
                var name = axis.ToString().ToLowerInvariant();
                if (!axesElement.TryGetProperty(name, out var a) || a.ValueKind != JsonValueKind.Object)
                {
                    throw new TierTableException($"The tier table has no axis '{name}'.");
                }

                var metric = a.TryGetProperty("metric", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                if (metric != Metrics[axis])
                {
                    throw new TierTableException($"Axis '{name}' must be measured by '{Metrics[axis]}'.");
                }

                var t = new AxisThresholds(metric, ReadNumber(a, "light", 0), ReadNumber(a, "standard", 0), ReadNumber(a, "heavy", 0), ReadNumber(a, "max", 0));
                if (!(t.Light > 0 && t.Light < t.Standard && t.Standard < t.Heavy && t.Heavy < t.Max))
                {
                    throw new TierTableException($"Axis '{name}' thresholds must be positive and strictly increasing.");
                }

                axes[axis] = t;
            }

            return new TierTable(version, calibration, npu, pair, reserve, axes);
        }
    }

    private static int ReadInt(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var v)
            ? v
            : throw new TierTableException($"The tier table field '{name}' must be a whole number.");

    private static double ReadNumber(JsonElement e, string name, double min)
    {
        if (!e.TryGetProperty(name, out var p) || p.ValueKind != JsonValueKind.Number || !p.TryGetDouble(out var v) || double.IsNaN(v) || v < min)
        {
            throw new TierTableException(string.Create(CultureInfo.InvariantCulture, $"The tier table field '{name}' must be a number of at least {min}."));
        }

        return v;
    }
}
