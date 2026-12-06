namespace Bazaar.Server.HardwareProbe.Linux.Tests;

/// <summary>An in-memory host: files by path and directory listings.</summary>
internal sealed class FakeHost : IHostFileReader
{
    public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, string[]> Directories { get; } = new(StringComparer.Ordinal);

    public Task<string?> ReadTextAsync(string path, CancellationToken ct) => Task.FromResult(Files.GetValueOrDefault(path));

    public bool Exists(string path) => Files.ContainsKey(path) || Directories.ContainsKey(path);

    public IReadOnlyList<string> List(string directory) => Directories.GetValueOrDefault(directory) ?? [];
}

internal sealed class FakeRunner : IProcessRunner
{
    public Dictionary<string, ProcessOutput> Results { get; } = new(StringComparer.Ordinal);

    public List<(string Exe, string[] Args, TimeSpan Timeout)> Calls { get; } = [];

    public Task<ProcessOutput> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct)
    {
        Calls.Add((executable, [.. arguments], timeout));
        return Task.FromResult(Results.GetValueOrDefault(executable) ?? ProcessOutput.Missing);
    }
}

/// <summary>The Linux provider against fakes (doc 74 section 14): no real hardware, fixtures only.</summary>
public sealed class LinuxProviderTests
{
    private const string _lspci = """
        01:00.0 VGA compatible controller [0300]: NVIDIA Corporation AD104 [GeForce RTX 4070] [10de:2786] (rev a1)
        00:02.0 VGA compatible controller [0300]: Intel Corporation Arrow Lake-U Graphics [8086:7d67] (rev 06)
        00:0b.0 Processing accelerators [1200]: Intel Corporation Meteor Lake NPU [8086:7e4c] (rev 04)
        """;

    private static FakeHost Host()
    {
        var host = new FakeHost();
        host.Files["/proc/cpuinfo"] = "processor\t: 0\nmodel name\t: Test CPU\nphysical id\t: 0\ncore id\t: 0\nflags\t: vmx avx2\n\nprocessor\t: 1\nphysical id\t: 0\ncore id\t: 0\n";
        host.Files["/proc/meminfo"] = "MemTotal: 32768000 kB\nMemAvailable: 1000 kB\nSwapTotal: 0 kB\n";
        host.Files["/dev/kvm"] = string.Empty;
        host.Files["/sys/module/kvm_intel/parameters/nested"] = "Y\n";
        host.Directories["/sys/class/drm"] = ["card0", "card0-DP-1", "renderD128"];
        host.Files["/sys/class/drm/card0/device/vendor"] = "0x10de\n";
        host.Files["/sys/class/drm/card0/device/device"] = "0x2786\n";
        host.Files["/sys/class/drm/card0/device/mem_info_vram_total"] = "12884901888\n";
        host.Directories["/sys/class/accel"] = ["accel0"];
        host.Files["/sys/class/accel/accel0/device/vendor"] = "0x8086\n";
        host.Directories["/sys/block"] = ["nvme0n1", "loop0", "sda"];
        host.Files["/sys/block/nvme0n1/size"] = "1000000\n";
        host.Files["/sys/block/sda/size"] = "2000000\n";
        host.Files["/sys/block/sda/queue/rotational"] = "1\n";
        host.Directories["/sys/class/net"] = ["lo", "eth0", "wlan0"];
        host.Files["/sys/class/net/eth0/speed"] = "1000\n";
        host.Files["/sys/class/net/wlan0/speed"] = "-1\n";
        host.Directories["/sys/class/power_supply"] = ["AC", "BAT0"];
        host.Files["/sys/class/power_supply/AC/type"] = "Mains\n";
        host.Files["/sys/class/power_supply/BAT0/type"] = "Battery\n";
        host.Files["/sys/class/power_supply/BAT0/status"] = "Discharging\n";
        return host;
    }

    private static FakeRunner Runner()
    {
        var runner = new FakeRunner();
        runner.Results["lspci"] = new ProcessOutput(true, false, 0, _lspci);
        runner.Results["nvidia-smi"] = new ProcessOutput(true, false, 0, "NVIDIA GeForce RTX 4070, 12282, 551.23, 0x278610DE\n");
        return runner;
    }

    private static async Task<(MergeResult Merged, FacetResult Raw)> ProbeAsync(FakeHost host, FakeRunner runner)
    {
        var provider = new LinuxHardwareProvider(host, runner, isLinux: true);
        var raw = await provider.ProbeAsync(new ProbeContext("server"), TestContext.Current.CancellationToken);
        return (FacetMerger.Merge([("linux", raw)]), raw);
    }

    private static string? Value(MergeResult m, string key, string attribute) => m.Facts.FirstOrDefault(f => f.DeviceKey == key && f.Attribute == attribute)?.Value;

    [Fact]
    public async Task A_full_host_yields_the_expected_facts()
    {
        var (m, _) = await ProbeAsync(Host(), Runner());

        Assert.Equal("2", Value(m, "cpu:0", "logical_threads"));
        Assert.Equal("1", Value(m, "cpu:0", "physical_cores"));
        Assert.Equal("avx2", Value(m, "cpu:0", "isa_flags"));
        Assert.Equal((32768000L * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture), Value(m, "memory:0", "total_bytes"));
        Assert.Equal("true", Value(m, "virt:0", "usable"));
        Assert.Equal("true", Value(m, "virt:0", "hardware_virtualization"));
        Assert.Equal("true", Value(m, "virt:0", "nested"));
        Assert.Equal("true", Value(m, "npu:accel0", "present"));
        Assert.Equal("intel", Value(m, "npu:accel0", "vendor"));
        Assert.Equal("true", Value(m, "power:battery", "on_battery"));
    }

    [Fact]
    public async Task One_gpu_seen_by_lspci_drm_and_nvidia_smi_is_one_device_with_the_authoritative_vram()
    {
        var (m, _) = await ProbeAsync(Host(), Runner());

        const string key = "gpu:pci:10de:2786";
        Assert.Equal(2, m.Facts.Where(f => f.Kind == FacetKind.Gpu).Select(f => f.DeviceKey).Distinct().Count());
        Assert.Equal("true", Value(m, key, "discrete"));
        Assert.Equal("nvidia", Value(m, key, "vendor"));
        Assert.Equal("551.23", Value(m, key, "driver_version"));
        // DRM and nvidia-smi are both authoritative and disagree by rounding; the deterministic tiebreak picks one, never an average.
        var vram = long.Parse(Value(m, key, "vram_bytes")!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains(vram, new[] { 12884901888L, 12282L * 1024 * 1024 });
    }

    [Fact]
    public async Task The_arrow_lake_integrated_gpu_is_integrated_not_discrete()
    {
        var (m, _) = await ProbeAsync(Host(), Runner());

        Assert.Equal("false", Value(m, "gpu:pci:8086:7d67", "discrete"));
        Assert.Equal("intel", Value(m, "gpu:pci:8086:7d67", "vendor"));
    }

    [Fact]
    public async Task A_missing_lspci_is_a_note_and_the_rest_still_reports()
    {
        var runner = new FakeRunner();

        var (m, raw) = await ProbeAsync(Host(), runner);

        Assert.Contains(raw.Notes, n => n.Code == "lspci.missing");
        Assert.DoesNotContain(raw.Notes, n => n.Code.StartsWith("nvidia-smi", StringComparison.Ordinal));
        Assert.Equal("2", Value(m, "cpu:0", "logical_threads"));
        Assert.Equal("12884901888", Value(m, "gpu:pci:10de:2786", "vram_bytes"));
    }

    [Fact]
    public async Task A_timed_out_lspci_is_a_timeout_note()
    {
        var runner = Runner();
        runner.Results["lspci"] = new ProcessOutput(true, true, -1, string.Empty);

        var (_, raw) = await ProbeAsync(Host(), runner);

        Assert.Contains(raw.Notes, n => n.Code == "lspci.timeout");
    }

    [Fact]
    public async Task Commands_use_fixed_argument_vectors_and_the_documented_timeouts()
    {
        var runner = Runner();

        await ProbeAsync(Host(), runner);

        var lspci = Assert.Single(runner.Calls, c => c.Exe == "lspci");
        Assert.Equal(["-nn"], lspci.Args);
        Assert.Equal(TimeSpan.FromSeconds(10), lspci.Timeout);
        Assert.Equal("--format=csv,noheader,nounits", Assert.Single(runner.Calls, c => c.Exe == "nvidia-smi").Args[1]);
    }

    [Fact]
    public async Task A_host_with_no_proc_files_reports_notes_not_an_exception()
    {
        var (m, raw) = await ProbeAsync(new FakeHost(), new FakeRunner());

        Assert.Contains(raw.Notes, n => n.Code == "cpuinfo.missing");
        Assert.Contains(raw.Notes, n => n.Code == "meminfo.missing");
        Assert.Null(Value(m, "cpu:0", "logical_threads"));
        Assert.Equal("false", Value(m, "virt:0", "usable"));
    }

    [Fact]
    public async Task A_down_network_link_and_virtual_disks_make_no_claim()
    {
        var (m, _) = await ProbeAsync(Host(), Runner());

        Assert.Equal("1000", Value(m, "net:eth0", "link_mbps"));
        Assert.Null(Value(m, "net:wlan0", "link_mbps"));
        Assert.DoesNotContain(m.Facts, f => f.DeviceKey == "disk:loop0");
        Assert.Equal("nvme", Value(m, "disk:nvme0n1", "medium"));
        Assert.Equal("hdd", Value(m, "disk:sda", "medium"));
        Assert.Equal((2000000L * 512).ToString(System.Globalization.CultureInfo.InvariantCulture), Value(m, "disk:sda", "total_bytes"));
    }

    [Fact]
    public void On_another_os_the_provider_is_not_applicable()
    {
        var provider = new LinuxHardwareProvider(new FakeHost(), new FakeRunner(), isLinux: false);

        Assert.Equal(ProbeApplicability.NotApplicable, provider.Applicability);
    }

    [Fact]
    public void The_manifest_is_a_provider_that_depends_on_hardware_probe_only()
    {
        var m = HardwareProbeLinuxComponent.ManifestDefinition;

        Assert.Equal("hardware-probe-linux", m.Id);
        Assert.Equal(Cdax.Core.ComponentKind.Provider, m.Kind);
        Assert.Equal(["hardware-probe"], m.DependsOn);
        Assert.False(m.EnabledByDefault);
    }

    [Fact]
    public async Task The_real_host_reader_reads_proc_meminfo_on_linux()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only");
        var text = await new SystemHostFileReader().ReadTextAsync("/proc/meminfo", TestContext.Current.CancellationToken);

        Assert.NotNull(text);
        Assert.True(LinuxParsers.ParseMeminfo(text).ContainsKey("MemTotal"));
        Assert.Null(await new SystemHostFileReader().ReadTextAsync("/proc/does-not-exist", TestContext.Current.CancellationToken));
        Assert.Empty(new SystemHostFileReader().List("/does-not-exist"));
    }

    [Fact]
    public async Task The_real_runner_reports_a_missing_tool_and_a_timeout_without_throwing()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only");
        var runner = new SystemProcessRunner();

        var missing = await runner.RunAsync("definitely-not-an-installed-tool", [], TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var ok = await runner.RunAsync("echo", ["hello"], TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var slow = await runner.RunAsync("sleep", ["30"], TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);

        Assert.False(missing.Started);
        Assert.True(ok.Succeeded);
        Assert.Equal("hello", ok.StdOut.Trim());
        Assert.True(slow.TimedOut);
        Assert.False(slow.Succeeded);
    }
}
