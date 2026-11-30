using System.Globalization;

namespace Bazaar.Server.HardwareProbe.Linux;

/// <summary>
/// The Linux facet provider (doc 74 section 5.2): <c>/proc</c>, <c>/sys</c>, <c>lspci</c>, DRM sysfs, <c>nvidia-smi</c> when present,
/// <c>/dev/kvm</c> and the NPU accel nodes. Reads go through <see cref="IHostFileReader"/> and <see cref="IProcessRunner"/> so the
/// whole provider runs against fakes. A missing tool is a note and no facts, never a failed probe. <c>rocm-smi</c> is not read: the
/// DRM <c>mem_info_vram_total</c> file carries the same number for AMD.
/// </summary>
public sealed class LinuxHardwareProvider(IHostFileReader files, IProcessRunner runner, bool isLinux) : IHardwareFacetProvider
{
    /// <summary>The <c>lspci</c> timeout (doc 74 section 5.2, PROPOSED).</summary>
    internal static readonly TimeSpan LspciTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The <c>nvidia-smi</c> timeout.</summary>
    internal static readonly TimeSpan NvidiaTimeout = TimeSpan.FromSeconds(10);

    private const string _source = "linux";

    private static readonly string[] _isaOfInterest = ["avx2", "avx512f", "amx_tile"];

    /// <inheritdoc />
    public string ProviderId => "linux";

    /// <inheritdoc />
    public ProbeApplicability Applicability => isLinux ? ProbeApplicability.Applicable : ProbeApplicability.NotApplicable;

    /// <inheritdoc />
    public async Task<FacetResult> ProbeAsync(ProbeContext context, CancellationToken ct)
    {
        var claims = new List<FacetClaim>();
        var notes = new List<ProbeNote>();

        var cpu = await ReadCpuAsync(claims, notes, ct).ConfigureAwait(false);
        await ReadMemoryAsync(claims, notes, ct).ConfigureAwait(false);
        await ReadGpusAsync(claims, notes, ct).ConfigureAwait(false);
        await ReadNpusAsync(claims, ct).ConfigureAwait(false);
        await ReadDisksAsync(claims, ct).ConfigureAwait(false);
        await ReadNetworkAsync(claims, ct).ConfigureAwait(false);
        await ReadVirtualizationAsync(claims, cpu, ct).ConfigureAwait(false);
        await ReadPowerAsync(claims, ct).ConfigureAwait(false);
        return new FacetResult(claims, notes);
    }

    private static FacetClaim Os(FacetKind kind, string key, string attribute, string value, string suffix = "proc", ClaimConfidence confidence = ClaimConfidence.Authoritative) =>
        new(kind, key, attribute, value, $"{_source}.{suffix}", confidence);

    private static string N(long v) => v.ToString(CultureInfo.InvariantCulture);

    private static string B(bool v) => v ? "true" : "false";

    private async Task<CpuInfo?> ReadCpuAsync(List<FacetClaim> claims, List<ProbeNote> notes, CancellationToken ct)
    {
        var text = await files.ReadTextAsync("/proc/cpuinfo", ct).ConfigureAwait(false);
        if (text is null)
        {
            notes.Add(new ProbeNote("cpuinfo.missing", "/proc/cpuinfo"));
            return null;
        }

        var cpu = LinuxParsers.ParseCpuInfo(text);
        if (cpu.Model.Length > 0)
        {
            claims.Add(Os(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.Model, cpu.Model));
        }

        if (cpu.LogicalThreads > 0)
        {
            claims.Add(Os(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.LogicalThreads, N(cpu.LogicalThreads)));
            // No physical id or core id pairs: report threads as the core count, labelled heuristic (Bazaar's own parsing rule).
            claims.Add(cpu.PhysicalCores is { } cores
                ? Os(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.PhysicalCores, N(cores))
                : Os(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.PhysicalCores, N(cpu.LogicalThreads), confidence: ClaimConfidence.Heuristic));
        }

        if (cpu.BaseMhz is { } mhz)
        {
            claims.Add(Os(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.BaseMhz, N(mhz), confidence: ClaimConfidence.Heuristic));
        }

        var isa = _isaOfInterest.Where(cpu.Flags.Contains).ToArray();
        claims.Add(Os(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.IsaFlags, string.Join(',', isa)));
        claims.Add(Os(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.HypervisorPresent, B(cpu.Flags.Contains("hypervisor"))));
        return cpu;
    }

    private async Task ReadMemoryAsync(List<FacetClaim> claims, List<ProbeNote> notes, CancellationToken ct)
    {
        var text = await files.ReadTextAsync("/proc/meminfo", ct).ConfigureAwait(false);
        if (text is null)
        {
            notes.Add(new ProbeNote("meminfo.missing", "/proc/meminfo"));
            return;
        }

        var mem = LinuxParsers.ParseMeminfo(text);
        foreach (var (key, attribute) in new[] { ("MemTotal", HardwareFacts.TotalBytes), ("MemAvailable", HardwareFacts.AvailableBytes), ("SwapTotal", HardwareFacts.SwapTotalBytes) })
        {
            if (mem.TryGetValue(key, out var value))
            {
                claims.Add(Os(FacetKind.Memory, HardwareFacts.MemoryKey, attribute, N(value)));
            }
        }
    }

    private async Task ReadGpusAsync(List<FacetClaim> claims, List<ProbeNote> notes, CancellationToken ct)
    {
        var lspci = await runner.RunAsync("lspci", ["-nn"], LspciTimeout, ct).ConfigureAwait(false);
        if (!lspci.Started)
        {
            notes.Add(new ProbeNote("lspci.missing", "lspci"));
        }
        else if (!lspci.Succeeded)
        {
            notes.Add(new ProbeNote(lspci.TimedOut ? "lspci.timeout" : "lspci.failed", "lspci"));
        }
        else
        {
            foreach (var d in LinuxParsers.ParseLspci(lspci.StdOut).Where(d => d.ClassCode != "1200"))
            {
                var key = HardwareFacts.GpuPciKey(d.VendorId, d.DeviceId);
                var vendor = GpuClassifier.VendorName(d.VendorId);
                claims.Add(Os(FacetKind.Gpu, key, HardwareFacts.Name, d.Description, "lspci", ClaimConfidence.Reported));
                claims.Add(Os(FacetKind.Gpu, key, HardwareFacts.Vendor, vendor, "lspci"));
                claims.Add(Os(FacetKind.Gpu, key, HardwareFacts.Discrete, B(GpuClassifier.IsDiscrete(vendor, d.Description)), "lspci", ClaimConfidence.Reported));
            }
        }

        // DRM sysfs carries VRAM for AMD and Intel discrete cards without a vendor tool.
        foreach (var card in files.List("/sys/class/drm").Where(n => n.StartsWith("card", StringComparison.Ordinal) && n.All(c => char.IsAsciiLetterOrDigit(c))))
        {
            var dir = $"/sys/class/drm/{card}/device";
            var vendor = LinuxParsers.ParseSysfsPciId(await files.ReadTextAsync($"{dir}/vendor", ct).ConfigureAwait(false));
            var device = LinuxParsers.ParseSysfsPciId(await files.ReadTextAsync($"{dir}/device", ct).ConfigureAwait(false));
            var vram = LinuxParsers.ParseSysfsLong(await files.ReadTextAsync($"{dir}/mem_info_vram_total", ct).ConfigureAwait(false));
            if (vendor is not null && device is not null && vram is { } bytes)
            {
                claims.Add(Os(FacetKind.Gpu, HardwareFacts.GpuPciKey(vendor, device), HardwareFacts.VramBytes, N(bytes), "drm"));
            }
        }

        var smi = await runner.RunAsync(
            "nvidia-smi", ["--query-gpu=name,memory.total,driver_version,pci.device_id", "--format=csv,noheader,nounits"], NvidiaTimeout, ct).ConfigureAwait(false);
        if (smi.Succeeded)
        {
            foreach (var g in LinuxParsers.ParseNvidiaSmi(smi.StdOut))
            {
                var key = HardwareFacts.GpuPciKey(g.VendorId, g.DeviceId);
                claims.Add(Os(FacetKind.Gpu, key, HardwareFacts.VramBytes, N(g.VramBytes), "nvidia-smi"));
                claims.Add(Os(FacetKind.Gpu, key, HardwareFacts.DriverVersion, g.DriverVersion, "nvidia-smi"));
                claims.Add(Os(FacetKind.Gpu, key, HardwareFacts.ComputeApi, "cuda", "nvidia-smi", ClaimConfidence.Reported));
            }
        }
        else if (smi.Started)
        {
            notes.Add(new ProbeNote(smi.TimedOut ? "nvidia-smi.timeout" : "nvidia-smi.failed", "nvidia-smi"));
        }
    }

    private async Task ReadNpusAsync(List<FacetClaim> claims, CancellationToken ct)
    {
        foreach (var node in files.List("/sys/class/accel").Where(n => n.StartsWith("accel", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var key = $"npu:{node}";
            claims.Add(Os(FacetKind.Npu, key, HardwareFacts.Present, "true", "accel"));
            var vendor = LinuxParsers.ParseSysfsPciId(await files.ReadTextAsync($"/sys/class/accel/{node}/device/vendor", ct).ConfigureAwait(false));
            if (vendor is not null)
            {
                claims.Add(Os(FacetKind.Npu, key, HardwareFacts.Vendor, GpuClassifier.VendorName(vendor), "accel"));
            }
        }
    }

    private async Task ReadDisksAsync(List<FacetClaim> claims, CancellationToken ct)
    {
        foreach (var name in files.List("/sys/block").Where(n => !LinuxParsers.IsVirtualBlock(n)).Order(StringComparer.Ordinal))
        {
            var sectors = LinuxParsers.ParseSysfsLong(await files.ReadTextAsync($"/sys/block/{name}/size", ct).ConfigureAwait(false));
            if (sectors is not { } s)
            {
                continue;
            }

            var rotational = await files.ReadTextAsync($"/sys/block/{name}/queue/rotational", ct).ConfigureAwait(false);
            var key = $"disk:{name}";
            claims.Add(Os(FacetKind.Disk, key, HardwareFacts.TotalBytes, N(s * 512), "sys.block"));
            claims.Add(Os(FacetKind.Disk, key, HardwareFacts.Medium, LinuxParsers.DiskMedium(name, rotational), "sys.block", ClaimConfidence.Reported));
        }
    }

    private async Task ReadNetworkAsync(List<FacetClaim> claims, CancellationToken ct)
    {
        foreach (var name in files.List("/sys/class/net").Where(n => n != "lo").Order(StringComparer.Ordinal))
        {
            // A link that is down reports -1 or errors on read: no claim, not a guess.
            if (LinuxParsers.ParseSysfsLong(await files.ReadTextAsync($"/sys/class/net/{name}/speed", ct).ConfigureAwait(false)) is { } mbps)
            {
                claims.Add(Os(FacetKind.Network, $"net:{name}", HardwareFacts.LinkMbps, N(mbps), "sys.net"));
            }
        }
    }

    private async Task ReadVirtualizationAsync(List<FacetClaim> claims, CpuInfo? cpu, CancellationToken ct)
    {
        var key = HardwareFacts.VirtualizationKey;
        var kvm = files.Exists("/dev/kvm");
        claims.Add(Os(FacetKind.Virtualization, key, HardwareFacts.Usable, B(kvm), "dev.kvm"));
        if (cpu is not null)
        {
            claims.Add(Os(FacetKind.Virtualization, key, HardwareFacts.HardwareVirtualization, B(cpu.Flags.Contains("vmx") || cpu.Flags.Contains("svm"))));
        }

        foreach (var module in new[] { "kvm_intel", "kvm_amd" })
        {
            var nested = await files.ReadTextAsync($"/sys/module/{module}/parameters/nested", ct).ConfigureAwait(false);
            if (nested is not null)
            {
                claims.Add(Os(FacetKind.Virtualization, key, HardwareFacts.Nested, B(nested.Trim() is "Y" or "1"), "sys.module"));
                break;
            }
        }
    }

    private async Task ReadPowerAsync(List<FacetClaim> claims, CancellationToken ct)
    {
        foreach (var supply in files.List("/sys/class/power_supply").Order(StringComparer.Ordinal))
        {
            var type = await files.ReadTextAsync($"/sys/class/power_supply/{supply}/type", ct).ConfigureAwait(false);
            if (type?.Trim() != "Battery")
            {
                continue;
            }

            var status = await files.ReadTextAsync($"/sys/class/power_supply/{supply}/status", ct).ConfigureAwait(false);
            claims.Add(Os(FacetKind.Power, "power:battery", HardwareFacts.OnBattery, B(status?.Trim() == "Discharging"), "sys.power"));
            return;
        }
    }
}
