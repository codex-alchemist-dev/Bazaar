using System.Globalization;

namespace Bazaar.Server.HardwareProbe.Windows;

/// <summary>The queries the Windows provider asks its source. Each is one fixed query with a fixed JSON shape.</summary>
public enum WindowsQuery
{
    /// <summary><c>Win32_Processor</c>: Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, VirtualizationFirmwareEnabled.</summary>
    Processor,

    /// <summary><c>Win32_ComputerSystem</c>: TotalPhysicalMemory, HypervisorPresent.</summary>
    ComputerSystem,

    /// <summary><c>Win32_VideoController</c>: Name, AdapterRAM, DriverVersion, PNPDeviceID.</summary>
    VideoController,

    /// <summary>The display class registry keys: MatchingDeviceId, MemorySize (the 64-bit <c>HardwareInformation.qwMemorySize</c>).</summary>
    VideoRegistry,

    /// <summary><c>Get-PhysicalDisk</c>: FriendlyName, Size, MediaType, BusType, DeviceId.</summary>
    PhysicalDisk,

    /// <summary><c>Get-NetAdapter</c>: Name, Mbps.</summary>
    NetAdapter,

    /// <summary>The Hyper-V feature: State.</summary>
    HyperV,

    /// <summary><c>Win32_Battery</c>: BatteryStatus.</summary>
    Battery,

    /// <summary>PnP devices whose name says NPU or neural: Name, DriverVersion.</summary>
    Npu,
}

/// <summary>
/// The port behind the Windows provider (doc 74 section 5.2, open question 5): a managed CIM call, a PowerShell fallback or a test
/// fake. It returns the JSON text of one query, or null when the query could not run. It never throws for a failed query.
/// </summary>
public interface IWindowsHardwareSource
{
    /// <summary>Runs one query. Null means it did not run (tool missing, timeout, access denied).</summary>
    Task<string?> QueryJsonAsync(WindowsQuery query, CancellationToken ct);
}

/// <summary>
/// The Windows facet provider (doc 74 section 5.2): WMI, the registry VRAM value, Hyper-V state, disks, adapters, battery and NPU
/// enumeration, all through <see cref="IWindowsHardwareSource"/>. The 64-bit registry VRAM is <see cref="ClaimConfidence.Authoritative"/>
/// and the capped 32-bit <c>AdapterRAM</c> is <see cref="ClaimConfidence.Heuristic"/> (a real 12 GB card reported about 2 GB). No
/// Windows-only API is used: a source can be a PowerShell subprocess, so this compiles and tests on any OS.
/// </summary>
public sealed class WindowsHardwareProvider(IWindowsHardwareSource source, bool isWindows) : IHardwareFacetProvider
{
    private const string _wmi = "windows.wmi";

    /// <inheritdoc />
    public string ProviderId => "windows";

    /// <inheritdoc />
    public ProbeApplicability Applicability => isWindows ? ProbeApplicability.Applicable : ProbeApplicability.NotApplicable;

    /// <inheritdoc />
    public async Task<FacetResult> ProbeAsync(ProbeContext context, CancellationToken ct)
    {
        var claims = new List<FacetClaim>();
        var notes = new List<ProbeNote>();

        var processor = await RowsAsync(WindowsQuery.Processor, notes, ct).ConfigureAwait(false);
        var system = await RowsAsync(WindowsQuery.ComputerSystem, notes, ct).ConfigureAwait(false);
        AddCpu(claims, processor);
        AddMemory(claims, system);
        await AddGpusAsync(claims, notes, ct).ConfigureAwait(false);
        await AddDisksAsync(claims, notes, ct).ConfigureAwait(false);
        await AddNetworkAsync(claims, notes, ct).ConfigureAwait(false);
        await AddVirtualizationAsync(claims, processor, system, notes, ct).ConfigureAwait(false);
        await AddNpusAsync(claims, notes, ct).ConfigureAwait(false);
        await AddPowerAsync(claims, notes, ct).ConfigureAwait(false);
        return new FacetResult(claims, notes);
    }

    private static string N(long v) => v.ToString(CultureInfo.InvariantCulture);

    private static string B(bool v) => v ? "true" : "false";

    private static FacetClaim W(FacetKind kind, string key, string attribute, string value, string src = _wmi, ClaimConfidence confidence = ClaimConfidence.Authoritative) =>
        new(kind, key, attribute, value, src, confidence);

    private async Task<IReadOnlyList<WindowsRow>> RowsAsync(WindowsQuery query, List<ProbeNote> notes, CancellationToken ct)
    {
        var json = await source.QueryJsonAsync(query, ct).ConfigureAwait(false);
        if (json is null)
        {
            notes.Add(new ProbeNote("wmi.unavailable", query.ToString().ToLowerInvariant()));
            return [];
        }

        return WindowsParsers.Rows(json);
    }

    private static void AddCpu(List<FacetClaim> claims, IReadOnlyList<WindowsRow> processors)
    {
        if (processors.Count == 0)
        {
            return;
        }

        // A multi-socket host reports one row per socket: cores and threads add up.
        var cores = processors.Sum(p => p.Number("NumberOfCores") ?? 0);
        var threads = processors.Sum(p => p.Number("NumberOfLogicalProcessors") ?? 0);
        if (processors[0].Text("Name") is { } name)
        {
            claims.Add(W(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.Model, name.Trim()));
        }

        if (cores > 0)
        {
            claims.Add(W(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.PhysicalCores, N(cores)));
        }

        if (threads > 0)
        {
            claims.Add(W(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.LogicalThreads, N(threads)));
        }

        if (processors[0].Number("MaxClockSpeed") is { } mhz)
        {
            claims.Add(W(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.BaseMhz, N(mhz), confidence: ClaimConfidence.Reported));
        }
    }

    private static void AddMemory(List<FacetClaim> claims, IReadOnlyList<WindowsRow> system)
    {
        if (system.Count > 0 && system[0].Number("TotalPhysicalMemory") is { } total)
        {
            claims.Add(W(FacetKind.Memory, HardwareFacts.MemoryKey, HardwareFacts.TotalBytes, N(total)));
        }
    }

    private async Task AddGpusAsync(List<FacetClaim> claims, List<ProbeNote> notes, CancellationToken ct)
    {
        var controllers = await RowsAsync(WindowsQuery.VideoController, notes, ct).ConfigureAwait(false);
        var index = 0;
        foreach (var row in controllers)
        {
            var name = row.Text("Name")?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            var pnp = row.Text("PNPDeviceID");
            var key = KeyOf(pnp, name, index++);
            var vendor = WindowsParsers.VendorOf(pnp, name);
            claims.Add(W(FacetKind.Gpu, key, HardwareFacts.Name, name, confidence: ClaimConfidence.Reported));
            claims.Add(W(FacetKind.Gpu, key, HardwareFacts.Vendor, vendor));
            claims.Add(W(FacetKind.Gpu, key, HardwareFacts.Discrete, B(GpuClassifier.IsDiscrete(vendor, name)), confidence: ClaimConfidence.Reported));
            if (row.Text("DriverVersion") is { Length: > 0 } driver)
            {
                claims.Add(W(FacetKind.Gpu, key, HardwareFacts.DriverVersion, driver));
            }

            // AdapterRAM is a capped 32-bit value: a heuristic that the registry value always beats.
            if (row.Number("AdapterRAM") is { } adapterRam and > 0)
            {
                claims.Add(W(FacetKind.Gpu, key, HardwareFacts.VramBytes, N(adapterRam), "windows.wmi.adapter_ram", ClaimConfidence.Heuristic));
            }
        }

        foreach (var row in await RowsAsync(WindowsQuery.VideoRegistry, notes, ct).ConfigureAwait(false))
        {
            if (WindowsParsers.PciIds(row.Text("MatchingDeviceId")) is { } ids && row.Number("MemorySize") is { } bytes and > 0)
            {
                claims.Add(W(FacetKind.Gpu, HardwareFacts.GpuPciKey(ids.Vendor, ids.Device), HardwareFacts.VramBytes, N(bytes), "windows.registry"));
            }
        }
    }

    private static string KeyOf(string? pnp, string name, int index) =>
        WindowsParsers.PciIds(pnp) is { } ids ? HardwareFacts.GpuPciKey(ids.Vendor, ids.Device) : HardwareFacts.HashedKey("gpu:name", name, index);

    private async Task AddDisksAsync(List<FacetClaim> claims, List<ProbeNote> notes, CancellationToken ct)
    {
        var index = 0;
        foreach (var row in await RowsAsync(WindowsQuery.PhysicalDisk, notes, ct).ConfigureAwait(false))
        {
            // The key is the friendly name hash and the index, never the serial number.
            var name = row.Text("FriendlyName") ?? "disk";
            var key = HardwareFacts.HashedKey("disk", name, index++);
            if (row.Number("Size") is { } size)
            {
                claims.Add(W(FacetKind.Disk, key, HardwareFacts.TotalBytes, N(size)));
            }

            claims.Add(W(FacetKind.Disk, key, HardwareFacts.Medium, WindowsParsers.DiskMedium(row.Text("BusType"), row.Text("MediaType")), confidence: ClaimConfidence.Reported));
        }
    }

    private async Task AddNetworkAsync(List<FacetClaim> claims, List<ProbeNote> notes, CancellationToken ct)
    {
        foreach (var row in await RowsAsync(WindowsQuery.NetAdapter, notes, ct).ConfigureAwait(false))
        {
            if (row.Text("Name") is { Length: > 0 } name && row.Number("Mbps") is { } mbps)
            {
                claims.Add(W(FacetKind.Network, $"net:{name}", HardwareFacts.LinkMbps, N(mbps)));
            }
        }
    }

    private async Task AddVirtualizationAsync(List<FacetClaim> claims, IReadOnlyList<WindowsRow> processors, IReadOnlyList<WindowsRow> system, List<ProbeNote> notes, CancellationToken ct)
    {
        var key = HardwareFacts.VirtualizationKey;
        var firmware = processors.Count > 0 ? processors[0].Bool("VirtualizationFirmwareEnabled") : null;
        var hypervisor = system.Count > 0 ? system[0].Bool("HypervisorPresent") : null;
        var hyperV = await RowsAsync(WindowsQuery.HyperV, notes, ct).ConfigureAwait(false);
        var enabled = hyperV.Count > 0 ? string.Equals(hyperV[0].Text("State"), "Enabled", StringComparison.OrdinalIgnoreCase) : (bool?)null;

        if (firmware is { } f)
        {
            claims.Add(W(FacetKind.Virtualization, key, HardwareFacts.HardwareVirtualization, B(f)));
        }

        if (hypervisor is { } h)
        {
            claims.Add(W(FacetKind.Virtualization, key, HardwareFacts.HypervisorPresent, B(h)));
        }

        // Usable needs the firmware switch on and the Hyper-V feature enabled. A fact that could not be read leaves it absent: unknown, never a guess.
        if (firmware is { } fw && enabled is { } hv)
        {
            claims.Add(W(FacetKind.Virtualization, key, HardwareFacts.Usable, B(fw && hv), "windows.hyperv"));
        }
    }

    private async Task AddNpusAsync(List<FacetClaim> claims, List<ProbeNote> notes, CancellationToken ct)
    {
        var index = 0;
        foreach (var row in await RowsAsync(WindowsQuery.Npu, notes, ct).ConfigureAwait(false))
        {
            var name = row.Text("Name");
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            var key = HardwareFacts.HashedKey("npu", name, index++);
            claims.Add(W(FacetKind.Npu, key, HardwareFacts.Present, "true", "windows.pnp", ClaimConfidence.Reported));
            claims.Add(W(FacetKind.Npu, key, HardwareFacts.Name, name, "windows.pnp", ClaimConfidence.Reported));
            if (row.Text("DriverVersion") is { Length: > 0 } driver)
            {
                claims.Add(W(FacetKind.Npu, key, HardwareFacts.DriverVersion, driver, "windows.pnp"));
            }
        }
    }

    private async Task AddPowerAsync(List<FacetClaim> claims, List<ProbeNote> notes, CancellationToken ct)
    {
        var battery = await RowsAsync(WindowsQuery.Battery, notes, ct).ConfigureAwait(false);
        if (battery.Count > 0)
        {
            // BatteryStatus 1 is "discharging".
            claims.Add(W(FacetKind.Power, "power:battery", HardwareFacts.OnBattery, B(battery[0].Number("BatteryStatus") == 1)));
        }
    }
}
