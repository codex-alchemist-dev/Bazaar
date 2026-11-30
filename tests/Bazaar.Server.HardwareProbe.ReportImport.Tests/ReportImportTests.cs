using System.Text.Json;
using Cdax.Settings;

namespace Bazaar.Server.HardwareProbe.ReportImport.Tests;

internal sealed class FakeFiles(params string[] texts) : IReportFileSource
{
    public int Reads { get; private set; }

    public IReadOnlyList<string>? LastDirectories { get; private set; }

    public Task<IReadOnlyList<string>> ReadReportsAsync(IReadOnlyList<string> directories, CancellationToken ct)
    {
        Reads++;
        LastDirectories = directories;
        return Task.FromResult<IReadOnlyList<string>>(texts);
    }
}

/// <summary>A settings store over a dictionary; values not set read as the key default.</summary>
internal sealed class FakeSettings : ISettingStore
{
    private readonly Dictionary<string, object> _values = new(StringComparer.Ordinal);

    public FakeSettings Set<T>(SettingKey<T> key, T value)
    {
        _values[key.Name] = value!;
        return this;
    }

    public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) =>
        Task.FromResult(_values.TryGetValue(key.Name, out var v) ? (T)v : key.Default);

    public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

internal sealed class FixedProfile(HardwareProfile? profile) : IHardwareProfileReader
{
    public Task<HardwareProfile?> CurrentAsync(string deviceId, CancellationToken ct) => Task.FromResult(profile);
}

/// <summary>CPU-Z and HWiNFO report import (doc 74 section 5.4 and 14): parsing, consent, confidence and path rules.</summary>
public sealed class ReportImportTests
{
    private const string _cpuZ = """
        CPU-Z TXT Report
        -------------------------------------------------------------------------

        Processors Information
        -------------------------------------------------------------------------
        Name                          Intel Core i7
        Codename                      Raptor Lake

        Display Adapters
        -------------------------------------------------------------------------
        Display adapter 0
        -------------------------------------------------------------------------
        Name                          NVIDIA GeForce RTX 4070
        Board Manufacturer            ASUSTeK
        Memory size                   12288 MBytes
        Shaders                       5888
        """;

    // Count before name: either order must work.
    private const string _cpuZReversed = """
        CPU-Z TXT Report
        Display adapter 0
        -------------------------------------------------------------------------
        Shaders                       5888
        Memory size                   12 GB
        Name                          NVIDIA GeForce RTX 4070
        """;

    private const string _hwInfo = """
        HWiNFO64 report
        [GPU #0: AMD Radeon RX 7800 XT]
          Video Memory: 16 GB
          Unified Shaders: 3840
        [Memory Module #0]
          Name: DDR5
        """;

    [Fact]
    public void CpuZ_blocks_give_name_vram_and_shaders_and_the_cpu_name_is_not_a_gpu()
    {
        var gpu = Assert.Single(ReportParser.ParseGpus(_cpuZ));

        Assert.Equal("NVIDIA GeForce RTX 4070", gpu.Name);
        Assert.Equal(12288L * 1024 * 1024, gpu.VramBytes);
        Assert.Equal(5888, gpu.ShaderCount);
        Assert.Equal(ReportFormat.CpuZ, ReportParser.Detect(_cpuZ));
    }

    [Fact]
    public void Name_and_count_may_appear_in_either_order()
    {
        var gpu = Assert.Single(ReportParser.ParseGpus(_cpuZReversed));

        Assert.Equal("NVIDIA GeForce RTX 4070", gpu.Name);
        Assert.Equal(5888, gpu.ShaderCount);
        Assert.Equal(12L * 1024 * 1024 * 1024, gpu.VramBytes);
    }

    [Fact]
    public void HwInfo_blocks_are_parsed_and_a_following_section_is_not_read_as_a_gpu()
    {
        var gpu = Assert.Single(ReportParser.ParseGpus(_hwInfo));

        Assert.Equal("AMD Radeon RX 7800 XT", gpu.Name);
        Assert.Equal(3840, gpu.ShaderCount);
        Assert.Equal(16L * 1024 * 1024 * 1024, gpu.VramBytes);
        Assert.Equal(ReportFormat.HwInfo, ReportParser.Detect(_hwInfo));
    }

    [Theory]
    [InlineData("")]
    [InlineData("complete nonsense\n\u0000\u0001 binary �")]
    [InlineData("Display adapter 0\nShaders  abc\nName\n")]
    public void Garbage_never_throws_and_yields_nothing_or_what_it_could_read(string text)
    {
        var gpus = ReportParser.ParseGpus(text);

        Assert.True(gpus.Count <= 1);
        Assert.All(gpus, g => Assert.NotEmpty(g.Name));
    }

    [Theory]
    [InlineData("12 GB", 12L * 1024 * 1024 * 1024)]
    [InlineData("12288 MBytes", 12288L * 1024 * 1024)]
    [InlineData("512 KB", 512L * 1024)]
    [InlineData("lots", null)]
    [InlineData("-3 GB", null)]
    public void Sizes_parse_to_bytes_or_null(string text, long? expected) =>
        Assert.Equal(expected, ReportParser.ParseSize(text));

    private static ReportImportProvider Provider(FakeFiles files, FakeSettings? settings, IHardwareProfileReader? profiles = null) =>
        new(files, settings, profiles is null ? null : () => profiles);

    private static Task<FacetResult> ProbeAsync(ReportImportProvider p) => p.ProbeAsync(new ProbeContext("server"), TestContext.Current.CancellationToken);

    [Fact]
    public async Task Without_consent_nothing_is_read_at_all()
    {
        var files = new FakeFiles(_cpuZ);

        var off = await ProbeAsync(Provider(files, new FakeSettings().Set(HardwareSettings.ReportImportPaths, ["/reports"])));
        var noStore = await ProbeAsync(Provider(files, null));

        Assert.Empty(off.Claims);
        Assert.Empty(noStore.Claims);
        Assert.Equal(0, files.Reads);
    }

    [Fact]
    public async Task With_consent_but_no_listed_path_nothing_is_read()
    {
        var files = new FakeFiles(_cpuZ);

        var result = await ProbeAsync(Provider(files, new FakeSettings().Set(HardwareSettings.ReportImportEnabled, true)));

        Assert.Empty(result.Claims);
        Assert.Equal(0, files.Reads);
    }

    [Fact]
    public async Task Consent_and_paths_yield_imported_claims_from_only_the_listed_directories()
    {
        var files = new FakeFiles(_cpuZ, _hwInfo);
        var settings = new FakeSettings().Set(HardwareSettings.ReportImportEnabled, true).Set(HardwareSettings.ReportImportPaths, ["/home/me/reports"]);

        var result = await ProbeAsync(Provider(files, settings));

        Assert.Equal(["/home/me/reports"], files.LastDirectories);
        Assert.All(result.Claims, c => Assert.Equal(ClaimConfidence.Imported, c.Confidence));
        Assert.Contains(result.Claims, c => c.Source == "report_import.cpuz" && c.Attribute == HardwareFacts.ShaderCount && c.Value == "5888");
        Assert.Contains(result.Claims, c => c.Source == "report_import.hwinfo" && c.Attribute == HardwareFacts.Name);
    }

    [Fact]
    public async Task A_gpu_in_a_report_attaches_to_the_existing_device_with_the_same_name()
    {
        var profile = new HardwareProfile("server", 1, DateTimeOffset.UnixEpoch, DeviceClass.Server, "os_probe",
            [new MergedFact(FacetKind.Gpu, "gpu:pci:10de:2786", HardwareFacts.Name, "nvidia geforce rtx 4070", "lspci", ClaimConfidence.Reported)], []);
        var settings = new FakeSettings().Set(HardwareSettings.ReportImportEnabled, true).Set(HardwareSettings.ReportImportPaths, ["/r"]);

        var result = await ProbeAsync(Provider(new FakeFiles(_cpuZ), settings, new FixedProfile(profile)));

        Assert.All(result.Claims, c => Assert.Equal("gpu:pci:10de:2786", c.DeviceKey));
    }

    [Fact]
    public async Task An_os_fact_beats_the_imported_report_and_the_profile_says_it_used_a_report_only_when_it_won()
    {
        var settings = new FakeSettings().Set(HardwareSettings.ReportImportEnabled, true).Set(HardwareSettings.ReportImportPaths, ["/r"]);
        var report = await ProbeAsync(Provider(new FakeFiles(_cpuZ), settings));
        var os = new FacetResult([new FacetClaim(FacetKind.Gpu, report.Claims[0].DeviceKey, HardwareFacts.Name, "OS name", "windows.wmi", ClaimConfidence.Authoritative)], []);

        var merged = FacetMerger.Merge([("windows", os), ("report-import", report)]);

        Assert.Equal("OS name", merged.Facts.Single(f => f.Attribute == HardwareFacts.Name).Value);
        Assert.Equal(FacetMerger.WithReportSource, merged.Source);
    }

    [Fact]
    public async Task The_directory_source_reads_only_top_level_small_text_files()
    {
        var root = Directory.CreateTempSubdirectory("bazaar-report-import-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), _cpuZ, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(root, "b.log"), "ignored", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(root, "big.txt"), new string('x', DirectoryReportFileSource.MaxBytes + 1), TestContext.Current.CancellationToken);
            Directory.CreateDirectory(Path.Combine(root, "sub"));
            await File.WriteAllTextAsync(Path.Combine(root, "sub", "deep.txt"), "deep", TestContext.Current.CancellationToken);

            var texts = await new DirectoryReportFileSource().ReadReportsAsync([root, Path.Combine(root, "missing")], TestContext.Current.CancellationToken);

            Assert.Equal(_cpuZ, Assert.Single(texts));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task The_directory_source_does_not_follow_a_link_out_of_the_configured_path()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        var outside = Directory.CreateTempSubdirectory("bazaar-report-outside-").FullName;
        var root = Directory.CreateTempSubdirectory("bazaar-report-root-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(outside, "secret.txt"), "secret", TestContext.Current.CancellationToken);
            File.CreateSymbolicLink(Path.Combine(root, "link.txt"), Path.Combine(outside, "secret.txt"));
            Directory.CreateSymbolicLink(Path.Combine(root, "dirlink"), outside);

            var viaFileLink = await new DirectoryReportFileSource().ReadReportsAsync([root], TestContext.Current.CancellationToken);
            var viaDirLink = await new DirectoryReportFileSource().ReadReportsAsync([Path.Combine(root, "dirlink")], TestContext.Current.CancellationToken);

            Assert.Empty(viaFileLink);
            Assert.Empty(viaDirLink);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void The_manifest_is_an_off_by_default_provider_that_depends_on_hardware_probe_only()
    {
        var m = HardwareProbeReportImportComponent.ManifestDefinition;

        Assert.Equal("hardware-probe-report-import", m.Id);
        Assert.Equal(Cdax.Core.ComponentKind.Provider, m.Kind);
        Assert.Equal(["hardware-probe"], m.DependsOn);
        Assert.False(m.EnabledByDefault);
        Assert.False(HardwareSettings.ReportImportEnabled.Default);
    }
}
