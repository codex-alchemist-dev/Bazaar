using static Bazaar.Server.HardwareProbe.Tests.Claims;

namespace Bazaar.Server.HardwareProbe.Tests;

/// <summary>Facet merge (doc 74 section 5.1 and 14): highest confidence wins, no averaging, conflicts become notes.</summary>
public sealed class FacetMergerTests
{
    private const string _gpu = "gpu:pci:10de:2684";

    [Fact]
    public void Registry_vram_beats_the_capped_adapter_ram()
    {
        // Resibo's lesson: a 12 GB card reported about 2 GB through AdapterRAM, while the registry value is right.
        var registry = Result(C(FacetKind.Gpu, _gpu, HardwareFacts.VramBytes, "13743895347", "windows.registry", ClaimConfidence.Authoritative));
        var adapterRam = Result(C(FacetKind.Gpu, _gpu, HardwareFacts.VramBytes, "2147483648", "windows.wmi", ClaimConfidence.Heuristic));

        var merged = FacetMerger.Merge([("windows", adapterRam), ("windows2", registry)]);

        var fact = Assert.Single(merged.Facts);
        Assert.Equal("13743895347", fact.Value);
        Assert.Equal("windows.registry", fact.Source);
    }

    [Fact]
    public void The_outcome_does_not_depend_on_provider_order_and_values_are_never_averaged()
    {
        var a = Result(C(FacetKind.Gpu, _gpu, HardwareFacts.VramBytes, "100", "a", ClaimConfidence.Reported));
        var b = Result(C(FacetKind.Gpu, _gpu, HardwareFacts.VramBytes, "300", "b", ClaimConfidence.Reported));

        var one = FacetMerger.Merge([("p1", a), ("p2", b)]);
        var two = FacetMerger.Merge([("p2", b), ("p1", a)]);

        Assert.Equal(one.Facts[0].Value, two.Facts[0].Value);
        Assert.DoesNotContain(one.Facts, f => f.Value == "200");
    }

    [Fact]
    public void A_disagreement_is_a_conflict_note_naming_sources_not_values()
    {
        var merged = FacetMerger.Merge(
        [
            ("w", Result(C(FacetKind.Gpu, _gpu, HardwareFacts.VramBytes, "13743895347", "windows.registry", ClaimConfidence.Authoritative))),
            ("v", Result(C(FacetKind.Gpu, _gpu, HardwareFacts.VramBytes, "999", "vulkan.heap", ClaimConfidence.Reported))),
        ]);

        var note = Assert.Single(merged.Notes, n => n.Code == FacetMerger.ConflictCode);
        Assert.Contains("windows.registry over vulkan.heap", note.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("13743895347", note.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Agreeing_claims_raise_no_conflict()
    {
        var merged = FacetMerger.Merge(
        [
            ("a", Result(C(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.LogicalThreads, "16", "x", ClaimConfidence.Reported))),
            ("b", Result(C(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.LogicalThreads, "16", "y", ClaimConfidence.Heuristic))),
        ]);

        Assert.Empty(merged.Notes);
        Assert.Single(merged.Facts);
    }

    [Fact]
    public void An_attribute_nobody_claimed_stays_absent()
    {
        var merged = FacetMerger.Merge([("a", Result(C(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.Model, "m", "x", ClaimConfidence.Reported)))]);
        var profile = new HardwareProfile("server", 1, DateTimeOffset.UnixEpoch, DeviceClass.Server, merged.Source, merged.Facts, merged.Notes);

        Assert.Null(profile.Get(HardwareFacts.CpuKey, HardwareFacts.LogicalThreads));
        Assert.Null(profile.GetLong(HardwareFacts.CpuKey, HardwareFacts.LogicalThreads));
    }

    [Fact]
    public void Provider_notes_are_kept_and_an_empty_merge_is_valid()
    {
        var merged = FacetMerger.Merge([("linux", new FacetResult([], [new ProbeNote("lspci.missing", "lspci")]))]);

        Assert.Empty(merged.Facts);
        Assert.Equal("lspci.missing", Assert.Single(merged.Notes).Code);
        Assert.Equal(FacetMerger.OsProbeSource, merged.Source);
    }

    [Fact]
    public void A_report_import_winner_changes_the_source()
    {
        var merged = FacetMerger.Merge([("report", Result(C(FacetKind.Gpu, _gpu, "shader_count", "5888", "report_import.cpuz", ClaimConfidence.Imported)))]);

        Assert.Equal(FacetMerger.WithReportSource, merged.Source);
    }

    [Fact]
    public void A_report_that_loses_every_merge_does_not_change_the_source()
    {
        var merged = FacetMerger.Merge(
        [
            ("w", Result(C(FacetKind.Gpu, _gpu, HardwareFacts.VramBytes, "1", "windows.registry", ClaimConfidence.Authoritative))),
            ("r", Result(C(FacetKind.Gpu, _gpu, HardwareFacts.VramBytes, "2", "report_import.cpuz", ClaimConfidence.Imported))),
        ]);

        Assert.Equal(FacetMerger.OsProbeSource, merged.Source);
    }
}
