using Bazaar.Contracts.HardwareProbe;
using static Bazaar.Server.HardwareProbe.Tests.Claims;

namespace Bazaar.Server.HardwareProbe.Tests;

/// <summary>Tier table, evaluator and overrides (doc 74 section 5.3 and 14).</summary>
public sealed class TierTests
{
    private static readonly IReadOnlyDictionary<HardwareAxis, HardwareTier> _noPins = new Dictionary<HardwareAxis, HardwareTier>();

    private static TableTierSource Source() => new(TierTable.LoadShipped());

    [Fact]
    public void The_shipped_table_loads_validates_and_is_uncalibrated()
    {
        var table = TierTable.LoadShipped();

        Assert.Equal(1, table.Version);
        Assert.Equal("uncalibrated", table.Calibration);
        Assert.False(table.Calibrated);
        Assert.Equal(Enum.GetValues<HardwareAxis>().Length, table.Axes.Count);
    }

    [Fact]
    public void A_report_from_the_shipped_table_says_it_is_not_calibrated()
    {
        var report = HardwareDtoMapper.ToReport(Source().Evaluate(Profile(Typical()), _noPins));

        Assert.False(report.Calibrated);
        Assert.Equal("uncalibrated", report.Calibration);
    }

    [Fact]
    public void A_typical_host_gets_the_expected_axis_tiers()
    {
        var t = Source().Evaluate(Profile(Typical()), _noPins);

        Assert.Equal(HardwareTier.Heavy, t.Of(HardwareAxis.Compute));       // 16 threads
        Assert.Equal(HardwareTier.Heavy, t.Of(HardwareAxis.Memory));        // 32 GB
        Assert.Equal(HardwareTier.Heavy, t.Of(HardwareAxis.Graphics));      // 12 GB
        Assert.Equal(HardwareTier.Heavy, t.Of(HardwareAxis.Accelerator));   // 12 GB
        Assert.Equal(HardwareTier.Heavy, t.Of(HardwareAxis.Storage));       // 1 TB
        Assert.Equal(HardwareTier.Heavy, t.Of(HardwareAxis.Virtualization)); // (32768-4096)/6144 = 4 pairs
    }

    [Theory]
    [InlineData(3, HardwareTier.Floor)]
    [InlineData(4, HardwareTier.Light)]
    [InlineData(7, HardwareTier.Light)]
    [InlineData(8, HardwareTier.Standard)]
    [InlineData(16, HardwareTier.Heavy)]
    [InlineData(32, HardwareTier.Max)]
    public void Thresholds_are_inclusive_at_the_boundary(int threads, HardwareTier expected)
    {
        var profile = Profile([F(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.LogicalThreads, threads.ToString(System.Globalization.CultureInfo.InvariantCulture))]);

        Assert.Equal(expected, Source().Evaluate(profile, _noPins).Of(HardwareAxis.Compute));
    }

    [Fact]
    public void Missing_facts_yield_floor_never_a_guess()
    {
        var t = Source().Evaluate(Profile([]), _noPins);

        Assert.All(t.Axes, a => Assert.Equal(HardwareTier.Floor, a.Tier));
    }

    [Fact]
    public void Unusable_virtualization_is_floor_even_with_plenty_of_ram()
    {
        var facts = Typical().Where(f => f.Attribute != HardwareFacts.Usable).Append(F(FacetKind.Virtualization, HardwareFacts.VirtualizationKey, HardwareFacts.Usable, "false"));

        Assert.Equal(HardwareTier.Floor, Source().Evaluate(Profile(facts), _noPins).Of(HardwareAxis.Virtualization));
    }

    [Fact]
    public void A_present_npu_lifts_the_accelerator_axis_to_the_tables_equivalent()
    {
        var profile = Profile([F(FacetKind.Npu, "npu:0", HardwareFacts.Present, "true")]);

        Assert.Equal(HardwareTier.Light, Source().Evaluate(profile, _noPins).Of(HardwareAxis.Accelerator));
    }

    [Fact]
    public void An_override_pins_the_axis_and_is_marked()
    {
        var pins = new Dictionary<HardwareAxis, HardwareTier> { [HardwareAxis.Graphics] = HardwareTier.Light };

        var t = Source().Evaluate(Profile(Typical()), pins);

        Assert.Equal(HardwareTier.Light, t.Of(HardwareAxis.Graphics));
        Assert.True(t.Axes.Single(a => a.Axis == HardwareAxis.Graphics).Overridden);
        Assert.False(t.Axes.Single(a => a.Axis == HardwareAxis.Compute).Overridden);
    }

    [Fact]
    public void Overall_is_the_minimum_of_the_listed_axes_never_an_average()
    {
        var facts = Typical().Where(f => f.Kind != FacetKind.Gpu);

        var t = Source().Evaluate(Profile(facts), _noPins);

        Assert.Equal(HardwareTier.Floor, t.Overall(HardwareAxis.Compute, HardwareAxis.Graphics));
        Assert.Equal(HardwareTier.Heavy, t.Overall(HardwareAxis.Compute, HardwareAxis.Memory));
        Assert.Equal(HardwareTier.Floor, t.Overall());
    }

    [Fact]
    public void A_bench_calibration_marks_the_report_calibrated()
    {
        var json = ShippedJson().Replace("\"uncalibrated\"", "\"bench:r-2026-12\"", StringComparison.Ordinal);

        var table = TierTable.Parse(json);

        Assert.True(table.Calibrated);
        Assert.True(HardwareDtoMapper.ToReport(new TableTierSource(table).Evaluate(Profile([]), _noPins)).Calibrated);
    }

    [Theory]
    [InlineData("\"calibration\": \"uncalibrated\"", "\"calibration\": \"measured\"")]
    [InlineData("\"calibration\": \"uncalibrated\"", "\"calibration\": \"bench:\"")]
    [InlineData("\"light\": 4,", "\"light\": 40,")]
    [InlineData("\"metric\": \"ram_gb\"", "\"metric\": \"vram_gb\"")]
    [InlineData("\"version\": 1", "\"version\": 0")]
    [InlineData("\"storage\":", "\"disks\":")]
    public void A_malformed_table_is_refused(string find, string replace)
    {
        var json = ShippedJson().Replace(find, replace, StringComparison.Ordinal);

        Assert.NotEqual(ShippedJson(), json);
        Assert.Throws<TierTableException>(() => TierTable.Parse(json));
    }

    [Fact]
    public void Text_that_is_not_json_is_refused_without_quoting_it()
    {
        var ex = Assert.Throws<TierTableException>(() => TierTable.Parse("{ not json secret-token"));

        Assert.DoesNotContain("secret-token", ex.Message, StringComparison.Ordinal);
    }

    private static string ShippedJson()
    {
        using var stream = typeof(TierTable).Assembly.GetManifestResourceStream("Bazaar.Server.HardwareProbe.tier-table.json")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
