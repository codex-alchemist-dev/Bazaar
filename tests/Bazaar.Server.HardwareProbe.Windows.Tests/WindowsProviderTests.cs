namespace Bazaar.Server.HardwareProbe.Windows.Tests;

/// <summary>A source that answers each query from a dictionary, or null (query could not run).</summary>
internal sealed class FakeSource : IWindowsHardwareSource
{
    public Dictionary<WindowsQuery, string?> Answers { get; } = [];

    public Task<string?> QueryJsonAsync(WindowsQuery query, CancellationToken ct) => Task.FromResult(Answers.GetValueOrDefault(query));
}

internal sealed class FakeRunner(ProcessOutput result) : IProcessRunner
{
    public List<(string Exe, string[] Args, TimeSpan Timeout)> Calls { get; } = [];

    public Task<ProcessOutput> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct)
    {
        Calls.Add((executable, [.. arguments], timeout));
        return Task.FromResult(result);
    }
}

/// <summary>Windows parsing and the provider against fakes (doc 74 section 14): the single-object gotcha, the 12 GB VRAM case.</summary>
public sealed class WindowsProviderTests
{
    // ConvertTo-Json unwraps a one-element array into a bare object; this is what one GPU looks like.
    private const string _oneGpuBareObject = """{"Name":"NVIDIA GeForce RTX 4070","AdapterRAM":2147483648,"DriverVersion":"31.0.15.5123","PNPDeviceID":"PCI\\VEN_10DE&DEV_2786&SUBSYS_12345678&REV_A1\\4&1"}""";

    private const string _registryRow = """{"MatchingDeviceId":"pci\\ven_10de&dev_2786&subsys_12345678","MemorySize":13743895347}""";

    private static FakeSource Source()
    {
        var s = new FakeSource();
        s.Answers[WindowsQuery.Processor] = """{"Name":"Intel(R) Core(TM) Ultra 7","NumberOfCores":16,"NumberOfLogicalProcessors":22,"MaxClockSpeed":2200,"VirtualizationFirmwareEnabled":true}""";
        s.Answers[WindowsQuery.ComputerSystem] = """{"TotalPhysicalMemory":34359738368,"HypervisorPresent":true}""";
        s.Answers[WindowsQuery.VideoController] = _oneGpuBareObject;
        s.Answers[WindowsQuery.VideoRegistry] = _registryRow;
        s.Answers[WindowsQuery.PhysicalDisk] = """[{"FriendlyName":"Samsung SSD 990","Size":1000204886016,"MediaType":"SSD","BusType":"NVMe"},{"FriendlyName":"WD Blue","Size":2000398934016,"MediaType":"HDD","BusType":"SATA"}]""";
        s.Answers[WindowsQuery.NetAdapter] = """{"Name":"Ethernet","Mbps":2500}""";
        s.Answers[WindowsQuery.HyperV] = """{"State":"Enabled"}""";
        s.Answers[WindowsQuery.Battery] = string.Empty;
        s.Answers[WindowsQuery.Npu] = """{"Name":"Intel(R) AI Boost NPU"}""";
        return s;
    }

    private static async Task<MergeResult> MergedAsync(FakeSource source)
    {
        var raw = await new WindowsHardwareProvider(source, isWindows: true).ProbeAsync(new ProbeContext("server"), TestContext.Current.CancellationToken);
        return FacetMerger.Merge([("windows", raw)]);
    }

    private static string? Value(MergeResult m, string key, string attribute) => m.Facts.FirstOrDefault(f => f.DeviceKey == key && f.Attribute == attribute)?.Value;

    [Fact]
    public void A_single_object_a_list_and_nothing_all_normalise_to_rows()
    {
        Assert.Single(WindowsParsers.Rows("""{"Name":"a"}"""));
        Assert.Equal(2, WindowsParsers.Rows("""[{"Name":"a"},{"Name":"b"}]""").Count);
        Assert.Empty(WindowsParsers.Rows(string.Empty));
        Assert.Empty(WindowsParsers.Rows("null"));
        Assert.Empty(WindowsParsers.Rows("[]"));
        Assert.Empty(WindowsParsers.Rows("{ this is not json"));
        Assert.Empty(WindowsParsers.Rows("[1,2,3]"));
    }

    [Fact]
    public void Rows_flatten_numbers_booleans_and_strings_and_skip_nested_values()
    {
        var row = Assert.Single(WindowsParsers.Rows("""{"N":42,"B":true,"S":"x","Nested":{"a":1},"Nothing":null}"""));

        Assert.Equal(42, row.Number("n"));
        Assert.True(row.Bool("B"));
        Assert.Equal("x", row.Text("S"));
        Assert.Null(row.Text("Nested"));
        Assert.Null(row.Text("Nothing"));
        Assert.Null(row.Number("S"));
    }

    [Theory]
    [InlineData("PCI\\VEN_10DE&DEV_2786&SUBSYS_1&REV_A1\\4&1", "10de", "2786")]
    [InlineData("pci\\ven_8086&dev_7d67", "8086", "7d67")]
    public void Pci_ids_come_out_of_pnp_ids(string pnp, string vendor, string device) =>
        Assert.Equal((vendor, device), WindowsParsers.PciIds(pnp));

    [Fact]
    public void A_pnp_id_without_pci_ids_has_none()
    {
        Assert.Null(WindowsParsers.PciIds("ROOT\\BASIC_RENDER"));
        Assert.Null(WindowsParsers.PciIds(null));
    }

    [Fact]
    public async Task The_registry_vram_beats_the_capped_adapter_ram_end_to_end()
    {
        // Resibo's real case: a 12 GB card reported about 2 GB through AdapterRAM; the registry says 12.78 GB.
        var m = await MergedAsync(Source());

        Assert.Equal("13743895347", Value(m, "gpu:pci:10de:2786", "vram_bytes"));
        Assert.Equal("windows.registry", m.Facts.First(f => f.Attribute == "vram_bytes").Source);
        Assert.Contains(m.Notes, n => n.Code == FacetMerger.ConflictCode);
    }

    [Fact]
    public async Task One_gpu_as_a_bare_object_is_one_device_and_zero_gpus_is_none()
    {
        var one = await MergedAsync(Source());
        var source = Source();
        source.Answers[WindowsQuery.VideoController] = string.Empty;
        source.Answers[WindowsQuery.VideoRegistry] = string.Empty;
        var none = await MergedAsync(source);

        Assert.Single(one.Facts.Where(f => f.Kind == FacetKind.Gpu).Select(f => f.DeviceKey).Distinct());
        Assert.Equal("true", Value(one, "gpu:pci:10de:2786", "discrete"));
        Assert.Equal("31.0.15.5123", Value(one, "gpu:pci:10de:2786", "driver_version"));
        Assert.DoesNotContain(none.Facts, f => f.Kind == FacetKind.Gpu);
    }

    [Fact]
    public async Task The_arrow_lake_generic_intel_graphics_is_integrated_and_arc_is_discrete()
    {
        var source = Source();
        source.Answers[WindowsQuery.VideoRegistry] = string.Empty;
        source.Answers[WindowsQuery.VideoController] = """
            [{"Name":"Intel(R) Graphics","PNPDeviceID":"PCI\\VEN_8086&DEV_7D67&SUBSYS_1"},
             {"Name":"Intel(R) Arc(TM) B580 Graphics","PNPDeviceID":"PCI\\VEN_8086&DEV_E20B&SUBSYS_1"}]
            """;

        var m = await MergedAsync(source);

        Assert.Equal("false", Value(m, "gpu:pci:8086:7d67", "discrete"));
        Assert.Equal("true", Value(m, "gpu:pci:8086:e20b", "discrete"));
    }

    [Fact]
    public async Task Cpu_memory_disks_network_and_npu_are_claimed()
    {
        var m = await MergedAsync(Source());

        Assert.Equal("22", Value(m, "cpu:0", "logical_threads"));
        Assert.Equal("16", Value(m, "cpu:0", "physical_cores"));
        Assert.Equal("34359738368", Value(m, "memory:0", "total_bytes"));
        Assert.Equal("2500", Value(m, "net:Ethernet", "link_mbps"));
        Assert.Equal(["hdd", "nvme"], m.Facts.Where(f => f.Kind == FacetKind.Disk && f.Attribute == "medium").Select(f => f.Value).Order(StringComparer.Ordinal));
        Assert.Equal("true", m.Facts.Single(f => f.Kind == FacetKind.Npu && f.Attribute == "present").Value);
    }

    [Fact]
    public async Task Disk_keys_never_contain_a_serial_number()
    {
        var source = Source();
        source.Answers[WindowsQuery.PhysicalDisk] = """{"FriendlyName":"Samsung SSD 990","SerialNumber":"S6XYZ123456","Size":1,"MediaType":"SSD","BusType":"NVMe"}""";

        var m = await MergedAsync(source);

        Assert.DoesNotContain(m.Facts, f => f.DeviceKey.Contains("S6XYZ", StringComparison.Ordinal) || f.Value.Contains("S6XYZ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Virtualization_is_usable_only_when_firmware_and_hyperv_are_both_on()
    {
        var on = await MergedAsync(Source());
        var off = Source();
        off.Answers[WindowsQuery.HyperV] = """{"State":"Disabled"}""";
        var hyperVOff = await MergedAsync(off);
        var noFirmware = Source();
        noFirmware.Answers[WindowsQuery.Processor] = """{"Name":"x","NumberOfCores":1,"NumberOfLogicalProcessors":2,"VirtualizationFirmwareEnabled":false}""";
        var firmwareOff = await MergedAsync(noFirmware);

        Assert.Equal("true", Value(on, "virt:0", "usable"));
        Assert.Equal("false", Value(hyperVOff, "virt:0", "usable"));
        Assert.Equal("false", Value(firmwareOff, "virt:0", "usable"));
        Assert.Equal("true", Value(on, "virt:0", "hypervisor_present"));
    }

    [Fact]
    public async Task A_query_that_could_not_run_is_a_note_and_the_fact_stays_absent()
    {
        var source = Source();
        source.Answers[WindowsQuery.HyperV] = null;

        var m = await MergedAsync(source);

        Assert.Null(Value(m, "virt:0", "usable"));
        Assert.Contains(m.Notes, n => n.Code == "wmi.unavailable" && n.Detail == "hyperv");
    }

    [Fact]
    public async Task A_battery_row_says_discharging_only_for_status_one()
    {
        var source = Source();
        source.Answers[WindowsQuery.Battery] = """{"BatteryStatus":1}""";
        var onBattery = await MergedAsync(source);
        source.Answers[WindowsQuery.Battery] = """{"BatteryStatus":2}""";
        var plugged = await MergedAsync(source);

        Assert.Equal("true", Value(onBattery, "power:battery", "on_battery"));
        Assert.Equal("false", Value(plugged, "power:battery", "on_battery"));
    }

    [Fact]
    public void On_another_os_the_provider_is_not_applicable()
    {
        Assert.Equal(ProbeApplicability.NotApplicable, new WindowsHardwareProvider(new FakeSource(), isWindows: false).Applicability);
    }

    [Fact]
    public async Task The_powershell_source_runs_a_fixed_argument_vector_with_the_documented_timeout()
    {
        var runner = new FakeRunner(new ProcessOutput(true, false, 0, """{"a":1}"""));

        var json = await new PowerShellWindowsSource(runner).QueryJsonAsync(WindowsQuery.Processor, TestContext.Current.CancellationToken);

        Assert.Equal("""{"a":1}""", json);
        var call = Assert.Single(runner.Calls);
        Assert.Equal("powershell.exe", call.Exe);
        Assert.Equal(["-NoProfile", "-NonInteractive", "-Command"], call.Args[..3]);
        Assert.Equal(TimeSpan.FromSeconds(30), call.Timeout);
    }

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(true, true, 0)]
    [InlineData(true, false, 1)]
    public async Task A_failed_powershell_run_is_null_not_an_exception(bool started, bool timedOut, int exit)
    {
        var runner = new FakeRunner(new ProcessOutput(started, timedOut, exit, "partial"));

        Assert.Null(await new PowerShellWindowsSource(runner).QueryJsonAsync(WindowsQuery.Battery, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Every_script_is_fixed_text_with_no_placeholder_and_every_query_has_one()
    {
        Assert.Equal(Enum.GetValues<WindowsQuery>().Length, PowerShellWindowsSource.Scripts.Count);
        Assert.All(PowerShellWindowsSource.Scripts, s =>
        {
            Assert.DoesNotContain("{0}", s, StringComparison.Ordinal);
            Assert.Contains("ConvertTo-Json", s, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void The_manifest_is_a_provider_that_depends_on_hardware_probe_only()
    {
        var m = HardwareProbeWindowsComponent.ManifestDefinition;

        Assert.Equal("hardware-probe-windows", m.Id);
        Assert.Equal(Cdax.Core.ComponentKind.Provider, m.Kind);
        Assert.Equal(["hardware-probe"], m.DependsOn);
        Assert.False(m.EnabledByDefault);
    }
}
