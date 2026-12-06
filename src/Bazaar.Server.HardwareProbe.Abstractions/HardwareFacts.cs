namespace Bazaar.Server.HardwareProbe;

/// <summary>
/// The device keys and attribute names providers and consumers agree on (doc 74 section 5.2). A provider claims these names so the
/// tier table, the drift diff and the ledger read one vocabulary. Values are invariant text: numbers in base 10, booleans as
/// <c>true</c> or <c>false</c>, sizes in bytes.
/// </summary>
public static class HardwareFacts
{
    /// <summary>Device key of the one CPU entry.</summary>
    public const string CpuKey = "cpu:0";

    /// <summary>Device key of system memory.</summary>
    public const string MemoryKey = "memory:0";

    /// <summary>Device key of the virtualization facet.</summary>
    public const string VirtualizationKey = "virt:0";

    /// <summary>CPU model string (display only).</summary>
    public const string Model = "model";

    /// <summary>Physical core count.</summary>
    public const string PhysicalCores = "physical_cores";

    /// <summary>Logical thread count.</summary>
    public const string LogicalThreads = "logical_threads";

    /// <summary>Base clock in MHz.</summary>
    public const string BaseMhz = "base_mhz";

    /// <summary>Comma-separated ISA flags that matter (avx2, avx512, amx).</summary>
    public const string IsaFlags = "isa_flags";

    /// <summary>Whether a hypervisor is present under the OS.</summary>
    public const string HypervisorPresent = "hypervisor_present";

    /// <summary>Total memory in bytes.</summary>
    public const string TotalBytes = "total_bytes";

    /// <summary>Available memory in bytes.</summary>
    public const string AvailableBytes = "available_bytes";

    /// <summary>Swap or pagefile size in bytes.</summary>
    public const string SwapTotalBytes = "swap_total_bytes";

    /// <summary>Free bytes on a disk or volume.</summary>
    public const string FreeBytes = "free_bytes";

    /// <summary>Disk medium: nvme, ssd, hdd or unknown.</summary>
    public const string Medium = "medium";

    /// <summary>Vendor name.</summary>
    public const string Vendor = "vendor";

    /// <summary>Display name of an adapter.</summary>
    public const string Name = "name";

    /// <summary>True for a discrete GPU.</summary>
    public const string Discrete = "discrete";

    /// <summary>Device memory in bytes.</summary>
    public const string VramBytes = "vram_bytes";

    /// <summary>Driver version text. A change is drift of kind driver.changed.</summary>
    public const string DriverVersion = "driver_version";

    /// <summary>Shader or stream processor count, which WMI misreports and an imported report can correct.</summary>
    public const string ShaderCount = "shader_count";

    /// <summary>Compute API family, for example vulkan, directx, rocm or cuda.</summary>
    public const string ComputeApi = "compute_api";

    /// <summary>True when a device (an NPU) is present.</summary>
    public const string Present = "present";

    /// <summary>True when the host's hardware virtualization is on.</summary>
    public const string HardwareVirtualization = "hardware_virtualization";

    /// <summary>True when a VM backend can use virtualization on this host.</summary>
    public const string Usable = "usable";

    /// <summary>True when nested virtualization is available.</summary>
    public const string Nested = "nested";

    /// <summary>Link speed in Mbit/s.</summary>
    public const string LinkMbps = "link_mbps";

    /// <summary>True when the machine runs on battery.</summary>
    public const string OnBattery = "on_battery";

    /// <summary>True when thermal throttling was observed.</summary>
    public const string Throttling = "throttling";

    /// <summary>A GPU device key from PCI ids, for example <c>gpu:pci:10de:2684</c>. Ids are lower-cased hex without a prefix.</summary>
    public static string GpuPciKey(string vendorId, string deviceId) =>
        $"gpu:pci:{vendorId.ToLowerInvariant()}:{deviceId.ToLowerInvariant()}";

    /// <summary>A device key for a device with no PCI ids: the kind, a hash of the name and the index (doc 74 section 5.1).</summary>
    public static string HashedKey(string prefix, string name, int index) =>
        $"{prefix}:{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name)))[..12]}:{index}";
}
