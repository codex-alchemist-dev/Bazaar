using static Bazaar.Server.HardwareProbe.Tests.Claims;

namespace Bazaar.Server.HardwareProbe.Tests;

/// <summary>Hardware drift diff by device key (doc 74 section 8.1): every kind, and both directions.</summary>
public sealed class DriftDifferTests
{
    private const string _gpu = "gpu:pci:10de:2684";

    private static IReadOnlyList<DriftEvent> Diff(HardwareProfile? before, HardwareProfile after, DriftContext? context = null) =>
        DriftDiffer.Diff(before, after, context ?? new DriftContext(), DateTimeOffset.UnixEpoch);

    private static MergedFact[] Gpu12() =>
    [
        F(FacetKind.Gpu, _gpu, HardwareFacts.VramBytes, (12 * Gib).ToString(System.Globalization.CultureInfo.InvariantCulture)),
        F(FacetKind.Gpu, _gpu, HardwareFacts.Name, "RTX"),
        F(FacetKind.Gpu, _gpu, HardwareFacts.DriverVersion, "551.1"),
    ];

    [Fact]
    public void A_clean_environment_reports_clean()
    {
        Assert.Empty(Diff(Profile(Gpu12()), Profile(Gpu12(), version: 2)));
    }

    [Fact]
    public void The_first_profile_has_no_drift()
    {
        Assert.Empty(Diff(null, Profile(Gpu12())));
    }

    [Fact]
    public void A_new_device_is_info()
    {
        var e = Assert.Single(Diff(Profile([]), Profile(Gpu12(), 2)), x => x.Kind == DriftKind.DeviceAdded);

        Assert.Equal(DriftSeverity.Info, e.Severity);
        Assert.Equal(_gpu, e.Subject);
    }

    [Fact]
    public void A_removed_device_is_warn_and_error_when_a_pool_depends_on_it()
    {
        var warn = Assert.Single(Diff(Profile(Gpu12()), Profile([], 2)));
        var error = Assert.Single(Diff(Profile(Gpu12()), Profile([], 2), new DriftContext { PooledDevices = new HashSet<string> { _gpu } }));

        Assert.Equal((DriftKind.DeviceRemoved, DriftSeverity.Warn), (warn.Kind, warn.Severity));
        Assert.Equal(DriftSeverity.Error, error.Severity);
    }

    [Fact]
    public void A_renamed_adapter_is_not_a_removed_adapter()
    {
        var renamed = Gpu12().Select(f => f.Attribute == HardwareFacts.Name ? f with { Value = "RTX 4070 (new driver name)" } : f);

        var events = Diff(Profile(Gpu12()), Profile(renamed, 2));

        Assert.DoesNotContain(events, e => e.Kind is DriftKind.DeviceAdded or DriftKind.DeviceRemoved);
        Assert.Single(events, e => e.Kind == DriftKind.AttributeChanged && e.Severity == DriftSeverity.Info);
    }

    [Fact]
    public void Shrinking_memory_is_an_error_and_growing_it_is_info()
    {
        var small = Gpu12().Select(f => f.Attribute == HardwareFacts.VramBytes ? f with { Value = (2 * Gib).ToString(System.Globalization.CultureInfo.InvariantCulture) } : f);

        var shrunk = Assert.Single(Diff(Profile(Gpu12()), Profile(small, 2)));
        var grown = Assert.Single(Diff(Profile(small), Profile(Gpu12(), 2)));

        Assert.Equal(DriftSeverity.Error, shrunk.Severity);
        Assert.Equal(DriftSeverity.Info, grown.Severity);
    }

    [Fact]
    public void A_driver_change_is_info_and_warn_when_it_enters_a_refused_list()
    {
        var moved = Gpu12().Select(f => f.Attribute == HardwareFacts.DriverVersion ? f with { Value = "552.2" } : f);
        var refused = new DriftContext { RefusedDrivers = new HashSet<string> { $"{_gpu}|552.2" } };

        var plain = Assert.Single(Diff(Profile(Gpu12()), Profile(moved, 2)));
        var flagged = Assert.Single(Diff(Profile(Gpu12()), Profile(moved, 2), refused));

        Assert.Equal((DriftKind.DriverChanged, DriftSeverity.Info), (plain.Kind, plain.Severity));
        Assert.Equal(DriftSeverity.Warn, flagged.Severity);
    }

    [Fact]
    public void Lost_virtualization_is_an_error_only_when_a_vm_backend_is_configured()
    {
        var on = Profile([F(FacetKind.Virtualization, HardwareFacts.VirtualizationKey, HardwareFacts.Usable, "true")]);
        var off = Profile([F(FacetKind.Virtualization, HardwareFacts.VirtualizationKey, HardwareFacts.Usable, "false")], 2);

        var quiet = Assert.Single(Diff(on, off));
        var loud = Assert.Single(Diff(on, off, new DriftContext { VmBackendConfigured = true }));

        Assert.Equal((DriftKind.VirtualizationChanged, DriftSeverity.Warn), (quiet.Kind, quiet.Severity));
        Assert.Equal(DriftSeverity.Error, loud.Severity);
    }

    [Fact]
    public void A_different_source_is_info()
    {
        var e = Assert.Single(Diff(Profile([]), Profile([], 2, FacetMerger.WithReportSource)));

        Assert.Equal((DriftKind.SourceChanged, DriftSeverity.Info), (e.Kind, e.Severity));
    }

    [Fact]
    public void A_provider_that_goes_quiet_is_warn()
    {
        var context = new DriftContext
        {
            PreviousProviderFacts = new Dictionary<string, int> { ["linux"] = 12, ["vulkan"] = 0 },
            CurrentProviderFacts = new Dictionary<string, int> { ["linux"] = 0, ["vulkan"] = 0 },
        };

        var e = Assert.Single(Diff(Profile([]), Profile([], 2), context));

        Assert.Equal((DriftKind.ProbeDegraded, DriftSeverity.Warn), (e.Kind, e.Severity));
        Assert.Equal("provider:linux", e.Subject);
    }

    [Fact]
    public void The_fingerprint_has_no_device_key_so_two_installs_dedupe()
    {
        var a = Assert.Single(Diff(Profile(Gpu12()), Profile([], 2)));
        var other = Gpu12().Select(f => f with { DeviceKey = "gpu:pci:1002:744c" });
        var b = Assert.Single(Diff(Profile(other), Profile([], 2)));

        Assert.Equal(a.Fingerprint, b.Fingerprint);
        Assert.DoesNotContain("10de", a.Fingerprint, StringComparison.Ordinal);
    }
}
