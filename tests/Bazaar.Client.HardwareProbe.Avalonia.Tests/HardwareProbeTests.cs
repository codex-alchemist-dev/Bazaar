using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.HardwareProbe;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Client.HardwareProbe.Avalonia.Tests;

public sealed class HardwareProbeTests : IDisposable
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-hw-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private sealed class Provider(string id, params FacetClaim[] claims) : IClientFacetProvider
    {
        public string ProviderId => id;

        public Task<FacetResult> ProbeAsync(CancellationToken cancellationToken) => Task.FromResult(new FacetResult(claims, []));
    }

    private sealed class Throwing : IClientFacetProvider
    {
        public string ProviderId => "bad";

        public Task<FacetResult> ProbeAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("boom");
    }

    private sealed class Uploader(TierReport? answer) : IHardwareProfileUploader
    {
        public List<HardwareProfileDto> Sent { get; } = [];

        public bool Throw { get; set; }

        public Task<TierReport?> UploadAsync(HardwareProfileDto profile, CancellationToken cancellationToken)
        {
            Sent.Add(profile);
            return Throw ? throw new HttpRequestException("down") : Task.FromResult(answer);
        }
    }

    private sealed class MemoryCache : ITierCache
    {
        public CachedTier? Held { get; set; }

        public CachedTier? Load() => Held;

        public void Save(CachedTier cached) => Held = cached;
    }

    private static FacetClaim Claim(string attribute, string value, ClaimConfidence confidence, string source = "p", string kind = "gpu", string key = "gpu:pci:10de:2684") =>
        new(kind, key, attribute, value, source, confidence);

    private static TierReport Report(bool calibrated = false, int version = 3) =>
        new("dev", version, 1, calibrated ? "bench:r1" : "uncalibrated", calibrated, "desktop", [new AxisTierDto("graphics", "standard", false), new AxisTierDto("accelerator", "light", true)]);

    private static ClientHardwareProbe Probe(ITierCache cache, IHardwareProfileUploader? uploader, params IClientFacetProvider[] providers) =>
        new(providers, uploader, new ClientTierSource(cache), "dev", "desktop", "0.1.1", new FakeTimeProvider(_now));

    [Fact]
    public void The_highest_confidence_claim_wins_outright_and_the_disagreement_is_noted()
    {
        // Resibo's 12 GB card case: the registry value beats the capped AdapterRAM.
        var profile = ProfileMerger.Merge(
            [new FacetResult([Claim("vram_bytes", "2147483648", ClaimConfidence.Heuristic, "wmi.adapter_ram")], []), new FacetResult([Claim("vram_bytes", "13719961600", ClaimConfidence.Authoritative, "registry")], [])],
            "dev", "desktop", 1, _now);

        var fact = Assert.Single(profile.Facts);
        Assert.Equal("13719961600", fact.Value);
        Assert.Equal("registry", fact.Source);
        Assert.Equal("authoritative", fact.Confidence);
        Assert.Equal([ProfileMerger.ClaimConflict], profile.Notes);
    }

    [Fact]
    public void Equal_claims_make_no_note_and_an_absent_attribute_stays_absent()
    {
        var profile = ProfileMerger.Merge(
            [new FacetResult([Claim("vendor", "nvidia", ClaimConfidence.Reported)], []), new FacetResult([Claim("vendor", "nvidia", ClaimConfidence.Heuristic)], [])],
            "dev", "desktop", 1, _now);

        Assert.Empty(profile.Notes);
        Assert.DoesNotContain(profile.Facts, f => f.Attribute == "vram_bytes");
    }

    [Fact]
    public void A_merge_is_ordered_so_the_same_claims_give_the_same_profile()
    {
        var a = Claim("b", "1", ClaimConfidence.Reported, kind: "cpu", key: "cpu:0");
        var b = Claim("a", "1", ClaimConfidence.Reported, kind: "cpu", key: "cpu:0");
        var one = ProfileMerger.Merge([new FacetResult([a, b], [])], "dev", "desktop", 1, _now);
        var two = ProfileMerger.Merge([new FacetResult([b, a], [])], "dev", "desktop", 1, _now);

        Assert.Equal(one.Facts.Select(f => f.Attribute), two.Facts.Select(f => f.Attribute));
    }

    [Fact]
    public async Task The_runtime_provider_reports_threads_and_architecture_and_nothing_it_cannot_know()
    {
        var result = await new RuntimeFacetProvider().ProbeAsync(_ct);

        Assert.Contains(result.Claims, c => c.Attribute == "logical_threads");
        Assert.Contains(result.Claims, c => c.Attribute == "architecture");
        Assert.DoesNotContain(result.Claims, c => c.Kind is "gpu" or "npu");
    }

    [Fact]
    public void With_no_cached_report_graphics_and_accelerator_are_the_floor()
    {
        var source = new ClientTierSource(new MemoryCache());

        Assert.True(source.IsFallback);
        Assert.Equal("floor", source.TierOf("graphics"));
        Assert.Equal("floor", source.TierOf("accelerator"));
        Assert.Null(source.TierOf("compute"));
        Assert.Equal("floor", source.TierOrFloor("compute"));
    }

    [Fact]
    public void A_cached_report_survives_a_cold_start_through_the_file_cache()
    {
        var path = Path.Combine(_dir, "tier.json");
        new FileTierCache(path).Save(new CachedTier(Report(), _now, "stamp-1"));

        var source = new ClientTierSource(new FileTierCache(path));

        Assert.False(source.IsFallback);
        Assert.Equal("standard", source.TierOf("graphics"));
        Assert.Equal("stamp-1", source.Cached!.ProbeStamp);
    }

    [Fact]
    public void A_malformed_or_missing_cache_file_reads_as_no_cache_and_fails_small()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "tier.json");
        File.WriteAllText(path, "{ not json");

        Assert.Null(new FileTierCache(path).Load());
        Assert.Null(new FileTierCache(Path.Combine(_dir, "none.json")).Load());
        Assert.True(new ClientTierSource(new FileTierCache(path)).IsFallback);
    }

    [Fact]
    public async Task A_run_reports_the_profile_and_caches_the_servers_tier()
    {
        var cache = new MemoryCache();
        var uploader = new Uploader(Report());
        var probe = Probe(cache, uploader, new Provider("p", Claim("vendor", "nvidia", ClaimConfidence.Reported)));

        var run = await probe.RunAsync(_ct);

        Assert.True(run.Uploaded);
        Assert.Single(uploader.Sent);
        Assert.Equal(1, uploader.Sent[0].Version);
        Assert.Equal("standard", probe.Tiers.TierOf("graphics"));
        Assert.NotNull(cache.Held);

        var again = await probe.RunAsync(_ct);
        Assert.Equal(4, uploader.Sent[1].Version);
        Assert.True(again.Uploaded);
    }

    [Fact]
    public async Task A_failed_upload_leaves_the_cached_tier_in_force()
    {
        var cache = new MemoryCache { Held = new CachedTier(Report(), _now.AddDays(-1), "old") };
        var probe = Probe(cache, new Uploader(null), new Provider("p", Claim("vendor", "nvidia", ClaimConfidence.Reported)));

        var run = await probe.RunAsync(_ct);

        Assert.False(run.Uploaded);
        Assert.Equal("old", cache.Held.ProbeStamp);
        Assert.Equal("standard", probe.Tiers.TierOf("graphics"));
    }

    [Fact]
    public async Task An_uploader_that_throws_a_network_error_does_not_fail_the_run()
    {
        var probe = Probe(new MemoryCache(), new Uploader(Report()) { Throw = true }, new Provider("p", Claim("vendor", "nvidia", ClaimConfidence.Reported)));

        var run = await probe.RunAsync(_ct);

        Assert.False(run.Uploaded);
        Assert.Equal("floor", probe.Tiers.TierOf("graphics"));
    }

    [Fact]
    public async Task A_provider_that_throws_is_a_note_and_the_other_providers_still_count()
    {
        var probe = Probe(new MemoryCache(), null, new Throwing(), new Provider("p", Claim("vendor", "nvidia", ClaimConfidence.Reported)));

        var run = await probe.RunAsync(_ct);

        Assert.Contains("bad.failed", run.Profile.Notes);
        Assert.Single(run.Profile.Facts);
    }

    [Fact]
    public async Task With_no_uploader_nothing_is_sent_and_the_floor_stays()
    {
        var probe = Probe(new MemoryCache(), null, new Provider("p", Claim("vendor", "nvidia", ClaimConfidence.Reported)));

        var run = await probe.RunAsync(_ct);

        Assert.False(run.Uploaded);
        Assert.True(probe.Tiers.IsFallback);
    }

    [Fact]
    public async Task A_driver_change_makes_a_new_probe_due_and_the_same_state_does_not()
    {
        var cache = new MemoryCache();
        var first = Probe(cache, new Uploader(Report()), new Provider("p", Claim("driver_version", "1.0", ClaimConfidence.Reported)));
        await first.RunAsync(_ct);

        Assert.False(await first.IsDueAsync(_ct));
        var changed = Probe(cache, new Uploader(Report()), new Provider("p", Claim("driver_version", "2.0", ClaimConfidence.Reported)));
        Assert.True(await changed.IsDueAsync(_ct));
    }

    [Fact]
    public void Driver_text_is_cleaned_and_cut_before_it_is_shown()
    {
        Assert.Equal("ab", HardwarePaneViewModel.Clean("a\u0007b\n"));
        var cut = HardwarePaneViewModel.Clean(new string('x', 500));
        Assert.Equal(HardwarePaneViewModel.MaxValueLength + 3, cut.Length);
        Assert.EndsWith("...", cut, StringComparison.Ordinal);
    }

    private static void Pump(Window window)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static Window Show(Control view)
    {
        var window = new Window { Width = 900, Height = 900, Content = view };
        window.Show();
        Pump(window);
        return window;
    }

    private static T Find<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static string[] Texts(Window window) =>
        window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToArray();

    [AvaloniaFact]
    public void Without_a_probe_the_pane_says_it_is_not_connected_and_shows_no_button()
    {
        var window = Show(HardwarePaneView.Create(new HardwarePaneViewModel(null)));

        Assert.Equal("Hardware probing is not connected to this client.", Find<TextBlock>(window, "HardwareStatus").Text);
        Assert.Empty(window.GetVisualDescendants().OfType<Button>());
    }

    [AvaloniaFact]
    public async Task The_pane_shows_tiers_in_words_the_estimate_label_and_the_privacy_line()
    {
        var cache = new MemoryCache { Held = new CachedTier(Report(), _now.AddMinutes(-5), "s") };
        var probe = Probe(cache, null, new Provider("p", Claim("vendor", "nvidia", ClaimConfidence.Reported)));
        await probe.RunAsync(_ct);
        var pane = new HardwarePaneViewModel(probe, new FakeTimeProvider(_now));

        var window = Show(HardwarePaneView.Create(pane));
        var texts = Texts(window);

        Assert.Contains("Graphics: Standard", texts);
        Assert.Contains("Accelerator: Light (set by the operator)", texts);
        Assert.Contains(texts, t => t.Contains("an estimate: the table has not been benchmarked", StringComparison.Ordinal));
        Assert.Contains(texts, t => t.StartsWith("From the server's answer received 5 min ago", StringComparison.Ordinal));
        Assert.Contains("vendor: nvidia (reported)", texts);
        Assert.Contains(HardwarePaneViewModel.PrivacyLine, texts);
    }

    [AvaloniaFact]
    public void With_no_report_the_pane_says_the_floor_is_in_use()
    {
        var probe = Probe(new MemoryCache(), null);
        var window = Show(HardwarePaneView.Create(new HardwarePaneViewModel(probe, new FakeTimeProvider(_now))));

        Assert.Contains(Texts(window), t => t.StartsWith("No tier has been reported yet. Graphics and accelerator use the floor", StringComparison.Ordinal));
        Assert.Contains("Graphics: Floor", Texts(window));
    }

    [AvaloniaFact]
    public async Task Pressing_detect_again_probes_and_reports()
    {
        var uploader = new Uploader(Report(calibrated: true));
        var probe = Probe(new MemoryCache(), uploader, new Provider("p", Claim("vendor", "nvidia", ClaimConfidence.Reported)));
        var pane = new HardwarePaneViewModel(probe, new FakeTimeProvider(_now));
        var window = Show(HardwarePaneView.Create(pane));

        Find<Button>(window, "RedetectButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Yield();
        Pump(window);

        Assert.Single(uploader.Sent);
        Assert.DoesNotContain(Texts(window), t => t.Contains("an estimate", StringComparison.Ordinal));
        Assert.Contains("Probed and reported. The tiers below are the server's answer.", Texts(window));
    }

    [Fact]
    public void The_module_is_optional_and_registers_the_pane_and_the_hw_mnemonic()
    {
        var module = new HardwarePaneModule();
        var registry = new PaneRegistry();
        module.Register(registry, new PaneModuleContext());

        Assert.False(module.Manifest.EnabledByDefault);
        Assert.True(ModuleManifestValidator.Validate(module.Manifest).IsValid);
        Assert.Equal([PaneKinds.Hardware], registry.Kinds);
        Assert.Equal(["hw"], HardwarePaneModule.Commands.Select(c => c.Mnemonic));
        var pane = Assert.IsType<HardwarePaneViewModel>(registry.Create(new PaneDescriptor(PaneKinds.Hardware, string.Empty, string.Empty, JsonElement.Parse("{}"))));
        Assert.False(pane.IsConnected);
        Assert.True(registry.TryBuildView(pane, out var view));
        Assert.IsAssignableFrom<Control>(view);
    }
}
