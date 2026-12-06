using Npgsql;

namespace Bazaar.Server.HardwareProbe.Postgres.Tests;

/// <summary>The durable store against PostgreSQL, over the shipped <c>hardware_probe</c> migrations.</summary>
public class PostgresHardwareProfileStoreTests
{
    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private static HardwareProfile Profile(string device, int version, string vram = "12000000000") => new(
        device, version, _t0.AddMinutes(version), DeviceClass.Desktop, "linux+vulkan",
        [
            new MergedFact(FacetKind.Gpu, "gpu:pci:8086:e20b", "vram_bytes", vram, "vulkan.heap", ClaimConfidence.Reported),
            new MergedFact(FacetKind.Cpu, "cpu:0", "model", "Example CPU", "linux.cpuinfo", ClaimConfidence.Authoritative),
        ],
        [new ProbeNote("lspci.missing", "lspci was not found")]);

    private static DriftEvent Drift(Guid id, DriftKind kind = DriftKind.DeviceAdded, int minute = 0) => new(
        id, "server", kind, DriftSeverity.Warn, "gpu:pci:8086:e20b", "a device appeared", _t0.AddMinutes(minute), "desktop:device_added:gpu");

    [Fact]
    public async Task A_saved_profile_reads_back_unchanged_with_its_facts_notes_and_class()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ProbeDatabase.OpenAsync(ct);
        var store = new PostgresHardwareProfileStore(db.DataSource);
        var profile = Profile("server", 1);

        await store.SaveAsync(profile, new Dictionary<string, int> { ["linux"] = 5, ["vulkan"] = 3 }, ct);
        var back = await store.LatestAsync("server", ct);

        Assert.NotNull(back);
        Assert.Equal(profile.Version, back.Version);
        Assert.Equal(profile.DetectedAt, back.DetectedAt);
        Assert.Equal(DeviceClass.Desktop, back.DeviceClass);
        Assert.Equal(profile.Source, back.Source);
        Assert.Equal(profile.Facts, back.Facts);
        Assert.Equal(profile.Notes, back.Notes);
        Assert.Equal("12000000000", back.Get("gpu:pci:8086:e20b", "vram_bytes"));
    }

    [Fact]
    public async Task The_latest_profile_is_the_highest_version_and_an_unknown_device_has_none()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ProbeDatabase.OpenAsync(ct);
        var store = new PostgresHardwareProfileStore(db.DataSource);
        await store.SaveAsync(Profile("server", 1), new Dictionary<string, int>(), ct);
        await store.SaveAsync(Profile("server", 2, "16000000000"), new Dictionary<string, int>(), ct);
        await store.SaveAsync(Profile("laptop", 1), new Dictionary<string, int>(), ct);

        var latest = await store.LatestAsync("server", ct);

        Assert.Equal(2, latest!.Version);
        Assert.Equal("16000000000", latest.Get("gpu:pci:8086:e20b", "vram_bytes"));
        Assert.Null(await store.LatestAsync("nobody", ct));
    }

    [Fact]
    public async Task Saving_the_same_version_again_replaces_it()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ProbeDatabase.OpenAsync(ct);
        var store = new PostgresHardwareProfileStore(db.DataSource);
        await store.SaveAsync(Profile("server", 1), new Dictionary<string, int> { ["linux"] = 1 }, ct);

        await store.SaveAsync(Profile("server", 1, "1"), new Dictionary<string, int> { ["linux"] = 9 }, ct);

        Assert.Equal("1", (await store.LatestAsync("server", ct))!.Get("gpu:pci:8086:e20b", "vram_bytes"));
        Assert.Equal(9, (await store.ProviderFactsAsync("server", ct))["linux"]);
    }

    [Fact]
    public async Task Provider_fact_counts_are_those_of_the_latest_run_and_empty_for_an_unknown_device()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ProbeDatabase.OpenAsync(ct);
        var store = new PostgresHardwareProfileStore(db.DataSource);
        await store.SaveAsync(Profile("server", 1), new Dictionary<string, int> { ["linux"] = 5 }, ct);
        await store.SaveAsync(Profile("server", 2), new Dictionary<string, int> { ["linux"] = 4, ["vulkan"] = 2 }, ct);

        var counts = await store.ProviderFactsAsync("server", ct);

        Assert.Equal(new Dictionary<string, int> { ["linux"] = 4, ["vulkan"] = 2 }, counts);
        Assert.Empty(await store.ProviderFactsAsync("nobody", ct));
    }

    [Fact]
    public async Task A_new_store_over_the_same_database_sees_the_previous_profile_so_drift_survives_a_restart()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ProbeDatabase.OpenAsync(ct);
        await new PostgresHardwareProfileStore(db.DataSource).SaveAsync(Profile("server", 1), new Dictionary<string, int>(), ct);

        var afterRestart = new PostgresHardwareProfileStore(db.DataSource);

        Assert.Equal(1, (await afterRestart.LatestAsync("server", ct))!.Version);
    }

    [Fact]
    public async Task Every_drift_kind_round_trips_and_open_events_come_oldest_first()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ProbeDatabase.OpenAsync(ct);
        var store = new PostgresHardwareProfileStore(db.DataSource);
        var kinds = Enum.GetValues<DriftKind>();
        var events = kinds.Select((k, i) => Drift(Guid.NewGuid(), k, kinds.Length - i)).ToList();

        foreach (var e in events)
        {
            await store.AddDriftAsync(e, ct);
        }

        var open = await store.OpenDriftAsync(ct);

        Assert.Equal(kinds.Length, open.Count);
        Assert.Equal([.. events.OrderBy(e => e.At)], open);
    }

    [Fact]
    public async Task An_acknowledged_event_leaves_the_open_list_and_a_second_acknowledge_or_an_unknown_id_is_false()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ProbeDatabase.OpenAsync(ct);
        var store = new PostgresHardwareProfileStore(db.DataSource);
        var keep = Drift(Guid.NewGuid(), minute: 1);
        var done = Drift(Guid.NewGuid(), minute: 2);
        await store.AddDriftAsync(keep, ct);
        await store.AddDriftAsync(done, ct);

        Assert.True(await store.AcknowledgeAsync(done.EventId, ct));
        Assert.False(await store.AcknowledgeAsync(done.EventId, ct));
        Assert.False(await store.AcknowledgeAsync(Guid.NewGuid(), ct));

        Assert.Equal([keep], await store.OpenDriftAsync(ct));
    }

    [Fact]
    public async Task Adding_the_same_drift_event_twice_keeps_one_row()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ProbeDatabase.OpenAsync(ct);
        var store = new PostgresHardwareProfileStore(db.DataSource);
        var e = Drift(Guid.NewGuid());

        await store.AddDriftAsync(e, ct);
        await store.AddDriftAsync(e, ct);

        Assert.Single(await store.OpenDriftAsync(ct));
    }

    [Fact]
    public async Task Overrides_are_per_device_and_axis_and_a_null_tier_clears_the_pin()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ProbeDatabase.OpenAsync(ct);
        var store = new PostgresHardwareProfileStore(db.DataSource);

        await store.SetOverrideAsync("server", HardwareAxis.Accelerator, HardwareTier.Heavy, ct);
        await store.SetOverrideAsync("server", HardwareAxis.Memory, HardwareTier.Light, ct);
        await store.SetOverrideAsync("laptop", HardwareAxis.Memory, HardwareTier.Max, ct);
        await store.SetOverrideAsync("server", HardwareAxis.Accelerator, HardwareTier.Max, ct);

        var server = await store.OverridesAsync("server", ct);
        Assert.Equal(HardwareTier.Max, server[HardwareAxis.Accelerator]);
        Assert.Equal(HardwareTier.Light, server[HardwareAxis.Memory]);
        Assert.Equal(HardwareTier.Max, (await store.OverridesAsync("laptop", ct))[HardwareAxis.Memory]);

        await store.SetOverrideAsync("server", HardwareAxis.Accelerator, null, ct);

        Assert.DoesNotContain(HardwareAxis.Accelerator, (await store.OverridesAsync("server", ct)).Keys);
        Assert.Contains(HardwareAxis.Memory, (await store.OverridesAsync("server", ct)).Keys);
    }

    [Fact]
    public async Task Clearing_a_pin_that_does_not_exist_is_not_an_error()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ProbeDatabase.OpenAsync(ct);
        var store = new PostgresHardwareProfileStore(db.DataSource);

        await store.SetOverrideAsync("server", HardwareAxis.Storage, null, ct);

        Assert.Empty(await store.OverridesAsync("server", ct));
    }

    [Fact]
    public async Task A_profile_with_a_blank_device_or_a_version_below_one_is_refused_before_it_reaches_the_database()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ProbeDatabase.OpenAsync(ct);
        var store = new PostgresHardwareProfileStore(db.DataSource);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => store.SaveAsync(Profile(" ", 1), new Dictionary<string, int>(), ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => store.SaveAsync(Profile("server", 0), new Dictionary<string, int>(), ct));
    }

    [Fact]
    public async Task A_database_that_is_down_surfaces_as_an_exception_never_as_an_empty_profile()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var dead = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1;Pooling=false");
        var store = new PostgresHardwareProfileStore(dead);

        await Assert.ThrowsAnyAsync<Exception>(() => store.LatestAsync("server", ct));
    }
}
