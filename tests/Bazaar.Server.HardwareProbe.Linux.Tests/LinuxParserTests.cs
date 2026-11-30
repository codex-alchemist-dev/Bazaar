namespace Bazaar.Server.HardwareProbe.Linux.Tests;

/// <summary>Pure parsers over fixtures (doc 74 section 14): /proc/cpuinfo with and without ids, meminfo, lspci, nvidia-smi, sysfs.</summary>
public sealed class LinuxParserTests
{
    // Two sockets, two cores each, hyper-threaded: 8 processors, 4 distinct (physical id, core id) pairs.
    private const string _cpuInfoWithIds = """
        processor	: 0
        model name	: Intel(R) Xeon(R) Gold
        cpu MHz		: 2400.000
        physical id	: 0
        core id		: 0
        flags		: fpu vmx avx2 avx512f hypervisor

        processor	: 1
        physical id	: 0
        core id		: 1

        processor	: 2
        physical id	: 1
        core id		: 0

        processor	: 3
        physical id	: 1
        core id		: 1

        processor	: 4
        physical id	: 0
        core id		: 0

        processor	: 5
        physical id	: 0
        core id		: 1

        processor	: 6
        physical id	: 1
        core id		: 0

        processor	: 7
        physical id	: 1
        core id		: 1

        """;

    // An ARM or virtualized host: no physical id or core id.
    private const string _cpuInfoWithoutIds = """
        processor	: 0
        model name	: Neoverse-N1
        Features	: fp asimd

        processor	: 1
        model name	: Neoverse-N1
        Features	: fp asimd

        """;

    [Fact]
    public void Cpuinfo_with_ids_counts_distinct_physical_and_core_pairs()
    {
        var cpu = LinuxParsers.ParseCpuInfo(_cpuInfoWithIds);

        Assert.Equal(8, cpu.LogicalThreads);
        Assert.Equal(4, cpu.PhysicalCores);
        Assert.Equal("Intel(R) Xeon(R) Gold", cpu.Model);
        Assert.Equal(2400, cpu.BaseMhz);
        Assert.Contains("avx512f", cpu.Flags);
    }

    [Fact]
    public void Cpuinfo_without_ids_has_no_physical_core_count_and_falls_back_to_threads()
    {
        var cpu = LinuxParsers.ParseCpuInfo(_cpuInfoWithoutIds);

        Assert.Equal(2, cpu.LogicalThreads);
        Assert.Null(cpu.PhysicalCores);
        Assert.Contains("asimd", cpu.Flags);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a cpuinfo at all\n\n\n")]
    public void Garbage_cpuinfo_yields_zero_threads_and_never_throws(string text)
    {
        var cpu = LinuxParsers.ParseCpuInfo(text);

        Assert.Equal(0, cpu.LogicalThreads);
        Assert.Null(cpu.PhysicalCores);
    }

    [Fact]
    public void Meminfo_is_converted_from_kb_to_bytes_and_other_keys_are_ignored()
    {
        var mem = LinuxParsers.ParseMeminfo("MemTotal:       32768000 kB\nMemFree: 1 kB\nMemAvailable:   16384000 kB\nSwapTotal:       2048 kB\nbroken line\n");

        Assert.Equal(32768000L * 1024, mem["MemTotal"]);
        Assert.Equal(16384000L * 1024, mem["MemAvailable"]);
        Assert.Equal(2048L * 1024, mem["SwapTotal"]);
        Assert.False(mem.ContainsKey("MemFree"));
    }

    [Fact]
    public void Lspci_finds_display_controllers_and_accelerators_only()
    {
        const string text = """
            00:00.0 Host bridge [0600]: Intel Corporation Device [8086:7d14] (rev 06)
            00:02.0 VGA compatible controller [0300]: Intel Corporation Arrow Lake-U Graphics [8086:7d67] (rev 06)
            01:00.0 VGA compatible controller [0300]: NVIDIA Corporation AD104 [GeForce RTX 4070] [10de:2786] (rev a1)
            03:00.0 3D controller [0302]: NVIDIA Corporation GA100 [10DE:20B0]
            00:0b.0 Processing accelerators [1200]: Intel Corporation Meteor Lake NPU [8086:7e4c] (rev 04)
            garbage
            """;

        var devices = LinuxParsers.ParseLspci(text);

        Assert.Equal(["8086:7d67", "10de:2786", "10de:20b0", "8086:7e4c"], devices.Select(d => $"{d.VendorId}:{d.DeviceId}"));
        Assert.Equal("1200", devices[3].ClassCode);
        Assert.Contains("Arrow Lake-U Graphics", devices[0].Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Nvidia_smi_csv_is_parsed_with_mib_to_bytes_and_the_pci_id_split()
    {
        var gpus = LinuxParsers.ParseNvidiaSmi("NVIDIA GeForce RTX 4070, 12282, 551.23, 0x278610DE\n\nbad,row\n");

        var gpu = Assert.Single(gpus);
        Assert.Equal(12282L * 1024 * 1024, gpu.VramBytes);
        Assert.Equal("551.23", gpu.DriverVersion);
        Assert.Equal(("10de", "2786"), (gpu.VendorId, gpu.DeviceId));
    }

    [Theory]
    [InlineData("0x10de\n", "10de")]
    [InlineData("0x1002", "1002")]
    [InlineData("zzzz", null)]
    [InlineData(null, null)]
    public void Sysfs_pci_ids_are_four_hex_digits(string? text, string? expected) =>
        Assert.Equal(expected, LinuxParsers.ParseSysfsPciId(text));

    [Theory]
    [InlineData("nvme0n1", "0", "nvme")]
    [InlineData("sda", "0", "ssd")]
    [InlineData("sda", "1", "hdd")]
    [InlineData("vda", null, "unknown")]
    public void Disk_medium_comes_from_the_name_and_rotational_flag(string name, string? rotational, string expected) =>
        Assert.Equal(expected, LinuxParsers.DiskMedium(name, rotational));

    [Theory]
    [InlineData("loop3", true)]
    [InlineData("zram0", true)]
    [InlineData("dm-1", true)]
    [InlineData("sda", false)]
    [InlineData("nvme0n1", false)]
    public void Virtual_block_devices_are_not_disks(string name, bool isVirtual) =>
        Assert.Equal(isVirtual, LinuxParsers.IsVirtualBlock(name));
}
