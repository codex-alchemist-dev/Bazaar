using System.Globalization;

namespace Bazaar.Server.HardwareProbe.Linux;

/// <summary>CPU facts from <c>/proc/cpuinfo</c>.</summary>
/// <param name="Model">The model name, or empty.</param>
/// <param name="PhysicalCores">Distinct (physical id, core id) pairs, or null when the file has none.</param>
/// <param name="LogicalThreads">Number of <c>processor</c> entries.</param>
/// <param name="BaseMhz">Highest <c>cpu MHz</c> seen, rounded, or null.</param>
/// <param name="Flags">The flag set of the first processor.</param>
public sealed record CpuInfo(string Model, int? PhysicalCores, int LogicalThreads, int? BaseMhz, IReadOnlySet<string> Flags);

/// <summary>A PCI display or accelerator device from <c>lspci -nn</c>.</summary>
public sealed record PciDevice(string Slot, string ClassCode, string Description, string VendorId, string DeviceId);

/// <summary>One GPU from <c>nvidia-smi</c> CSV.</summary>
public sealed record NvidiaGpu(string Name, long VramBytes, string DriverVersion, string VendorId, string DeviceId);

/// <summary>
/// Pure parsers for the Linux sources (doc 74 section 5.2, 14). They take text and return values; none touches a file or a process.
/// Malformed input yields fewer facts, never an exception: the provider turns a missing fact into an absent claim.
/// </summary>
public static class LinuxParsers
{
    /// <summary>
    /// Parses <c>/proc/cpuinfo</c>. Physical cores are the distinct <c>physical id</c> and <c>core id</c> pairs and fall back to
    /// <c>null</c> (the caller then reports threads only) when the file has no such fields, as on many ARM and virtualized hosts
    /// (Bazaar's own parsing rule, PROPOSED).
    /// </summary>
    public static CpuInfo ParseCpuInfo(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var threads = 0;
        var model = string.Empty;
        int? mhz = null;
        IReadOnlySet<string>? flags = null;
        var pairs = new HashSet<(string Physical, string Core)>();
        string physical = string.Empty;
        string core = string.Empty;
        var sawCore = false;

        foreach (var raw in text.Split('\n'))
        {
            var colon = raw.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                if (raw.Trim().Length == 0 && sawCore)
                {
                    pairs.Add((physical, core));
                    sawCore = false;
                    physical = core = string.Empty;
                }

                continue;
            }

            var key = raw[..colon].Trim();
            var value = raw[(colon + 1)..].Trim();
            switch (key)
            {
                case "processor":
                    threads++;
                    break;
                case "model name" or "Model" or "cpu model" when model.Length == 0:
                    model = value;
                    break;
                case "physical id":
                    physical = value;
                    sawCore = true;
                    break;
                case "core id":
                    core = value;
                    sawCore = true;
                    break;
                case "cpu MHz" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var m):
                    mhz = Math.Max(mhz ?? 0, (int)Math.Round(m));
                    break;
                case "flags" or "Features" when flags is null:
                    flags = new HashSet<string>(value.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
                    break;
                default:
                    break;
            }
        }

        if (sawCore)
        {
            pairs.Add((physical, core));
        }

        var anyIds = text.Contains("physical id", StringComparison.Ordinal) && text.Contains("core id", StringComparison.Ordinal);
        return new CpuInfo(model, anyIds && pairs.Count > 0 ? pairs.Count : null, threads, mhz, flags ?? new HashSet<string>(StringComparer.Ordinal));
    }

    /// <summary>Parses <c>/proc/meminfo</c> into bytes. Missing keys are absent from the result.</summary>
    public static IReadOnlyDictionary<string, long> ParseMeminfo(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n'))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            var key = line[..colon].Trim();
            if (key is not ("MemTotal" or "MemAvailable" or "SwapTotal"))
            {
                continue;
            }

            var parts = line[(colon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 1 && long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0)
            {
                result[key] = parts.Length >= 2 && parts[1].Equals("kB", StringComparison.OrdinalIgnoreCase) ? n * 1024 : n;
            }
        }

        return result;
    }

    /// <summary>
    /// Parses <c>lspci -nn</c> lines for display controllers (class 0300, 0302, 0380) and processing accelerators (1200). A line looks
    /// like <c>00:02.0 VGA compatible controller [0300]: Intel Corporation Arrow Lake Graphics [8086:7d67] (rev 06)</c>.
    /// </summary>
    public static IReadOnlyList<PciDevice> ParseLspci(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var devices = new List<PciDevice>();
        foreach (var line in text.Split('\n'))
        {
            var space = line.IndexOf(' ', StringComparison.Ordinal);
            if (space <= 0)
            {
                continue;
            }

            var classOpen = line.IndexOf(" [", space, StringComparison.Ordinal);
            var classClose = classOpen < 0 ? -1 : line.IndexOf("]:", classOpen, StringComparison.Ordinal);
            if (classClose < 0)
            {
                continue;
            }

            var classCode = line[(classOpen + 2)..classClose];
            if (classCode is not ("0300" or "0302" or "0380" or "1200"))
            {
                continue;
            }

            var idOpen = line.LastIndexOf(" [", StringComparison.Ordinal);
            var idClose = line.IndexOf(']', idOpen < 0 ? 0 : idOpen);
            if (idOpen <= classClose || idClose < 0)
            {
                continue;
            }

            var ids = line[(idOpen + 2)..idClose].Split(':');
            if (ids.Length != 2 || ids[0].Length != 4 || ids[1].Length != 4)
            {
                continue;
            }

            var description = line[(classClose + 2)..idOpen].Trim();
            devices.Add(new PciDevice(line[..space], classCode, description, ids[0].ToLowerInvariant(), ids[1].ToLowerInvariant()));
        }

        return devices;
    }

    /// <summary>
    /// Parses <c>nvidia-smi --query-gpu=name,memory.total,driver_version,pci.device_id --format=csv,noheader,nounits</c>. The memory
    /// column is MiB; <c>pci.device_id</c> is <c>0xDDDDVVVV</c> (device id then vendor id).
    /// </summary>
    public static IReadOnlyList<NvidiaGpu> ParseNvidiaSmi(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var gpus = new List<NvidiaGpu>();
        foreach (var line in text.Split('\n'))
        {
            var cells = line.Split(',').Select(c => c.Trim()).ToArray();
            if (cells.Length != 4 || !long.TryParse(cells[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var mib) || mib < 0)
            {
                continue;
            }

            var id = cells[3].StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? cells[3][2..] : cells[3];
            if (id.Length != 8)
            {
                continue;
            }

            gpus.Add(new NvidiaGpu(cells[0], mib * 1024 * 1024, cells[2], id[4..].ToLowerInvariant(), id[..4].ToLowerInvariant()));
        }

        return gpus;
    }

    /// <summary>Parses a sysfs hex id such as <c>0x10de</c>. Returns null when it is not four hex digits.</summary>
    public static string? ParseSysfsPciId(string? text)
    {
        var t = text?.Trim().ToLowerInvariant();
        if (t is null)
        {
            return null;
        }

        if (t.StartsWith("0x", StringComparison.Ordinal))
        {
            t = t[2..];
        }

        return t.Length == 4 && t.All(Uri.IsHexDigit) ? t : null;
    }

    /// <summary>Parses a sysfs decimal number such as <c>mem_info_vram_total</c>. Returns null when absent or invalid.</summary>
    public static long? ParseSysfsLong(string? text) =>
        long.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : null;

    /// <summary>The disk medium from a <c>/sys/block</c> device name and its <c>queue/rotational</c> text.</summary>
    public static string DiskMedium(string name, string? rotational) =>
        name.StartsWith("nvme", StringComparison.Ordinal) ? "nvme"
        : rotational?.Trim() == "0" ? "ssd"
        : rotational?.Trim() == "1" ? "hdd"
        : "unknown";

    /// <summary>True for block devices that are not physical disks: loop, ram, zram, device-mapper, md.</summary>
    public static bool IsVirtualBlock(string name) =>
        name.StartsWith("loop", StringComparison.Ordinal) || name.StartsWith("ram", StringComparison.Ordinal)
        || name.StartsWith("zram", StringComparison.Ordinal) || name.StartsWith("dm-", StringComparison.Ordinal)
        || name.StartsWith("md", StringComparison.Ordinal) || name.StartsWith("sr", StringComparison.Ordinal);
}
