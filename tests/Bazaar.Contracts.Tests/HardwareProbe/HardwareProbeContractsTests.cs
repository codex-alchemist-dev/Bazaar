using System.Text.Json;
using Bazaar.Contracts.HardwareProbe;

namespace Bazaar.Contracts.Tests.HardwareProbe;

/// <summary>Wire round trips and names of the hardware probe records (doc 74 section 4, work package 1).</summary>
public sealed class HardwareProbeContractsTests
{
    private static HardwareProfileDto Profile() => new(
        "server", 3, new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero), "server", "os_probe",
        [new HardwareFactDto("gpu", "gpu:pci:10de:2684", "vram_bytes", "12884901888", "windows.registry", "authoritative")],
        ["claim.conflict"]);

    [Fact]
    public void Profile_round_trips_through_the_generated_context()
    {
        var json = JsonSerializer.Serialize(Profile(), HardwareProbeJsonContext.Default.HardwareProfileDto);
        var back = JsonSerializer.Deserialize(json, HardwareProbeJsonContext.Default.HardwareProfileDto);

        Assert.NotNull(back);
        Assert.Equal("server", back.DeviceId);
        Assert.Equal(3, back.Version);
        Assert.Equal("12884901888", Assert.Single(back.Facts).Value);
        Assert.Equal(["claim.conflict"], back.Notes);
    }

    [Fact]
    public void Names_are_snake_case()
    {
        var json = JsonSerializer.Serialize(Profile(), HardwareProbeJsonContext.Default.HardwareProfileDto);

        Assert.Contains("\"device_id\":\"server\"", json, StringComparison.Ordinal);
        Assert.Contains("\"detected_at\"", json, StringComparison.Ordinal);
        Assert.Contains("\"device_key\":\"gpu:pci:10de:2684\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Tier_report_round_trips_and_keeps_the_calibration_flag()
    {
        var report = new TierReport("pc-1", 2, 1, "uncalibrated", false, "desktop", [new AxisTierDto("graphics", "standard", false), new AxisTierDto("compute", "light", true)]);

        var json = JsonSerializer.Serialize(report, HardwareProbeJsonContext.Default.TierReport);
        var back = JsonSerializer.Deserialize(json, HardwareProbeJsonContext.Default.TierReport);

        Assert.NotNull(back);
        Assert.False(back.Calibrated);
        Assert.Equal("uncalibrated", back.Calibration);
        Assert.Equal(2, back.Axes.Count);
        Assert.True(back.Axes[1].Overridden);
        Assert.Contains("\"table_version\":1", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_members_are_skipped_so_a_newer_server_does_not_break_a_client()
    {
        const string json = """{"device_id":"d","version":1,"detected_at":"2026-11-30T00:00:00+00:00","device_class":"phone","source":"os_probe","facts":[],"notes":[],"future_field":42}""";

        var back = JsonSerializer.Deserialize(json, HardwareProbeJsonContext.Default.HardwareProfileDto);

        Assert.NotNull(back);
        Assert.Equal("phone", back.DeviceClass);
    }
}
