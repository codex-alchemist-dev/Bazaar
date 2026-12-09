using Bazaar.Degradation;
using Bazaar.Server.Playtest.Abstractions;
using Bazaar.Server.Vault.Writes;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Playtest.Host.Tests;

public sealed class PlaytestHostTests
{
    private static PlaytestScenario Scenario(params PlaytestAssertion[] a) =>
        new(PlaytestEngine.Godot, "build-1", "menu-flow", a, TimeSpan.FromSeconds(5));

    private sealed class Rig
    {
        public FakeGuest Guest { get; } = new();
        public RecordingPageWriter Pages { get; } = new();
        public PlaytestHostSettings Settings { get; init; } = new();
        public InMemoryStore Store { get; } = new();

        public PlaytestRunner Runner(HostProfile? profile = null)
        {
            var provider = new FakeProvider(Guest, profile);
            return new PlaytestRunner(
                new GuestEngineHeadlessHost(provider, Settings),
                new GuestProjectHasher(provider, Settings),
                new VaultPlaytestNoteWriter(Pages, Settings),
                Store,
                new PlaytestSettings());
        }
    }

    private sealed class InMemoryStore : IPlaytestRunStore
    {
        public Dictionary<Guid, PlaytestResult> Runs { get; } = [];
        public Task SaveAsync(PlaytestResult result, CancellationToken ct) { Runs[result.RunId] = result; return Task.CompletedTask; }
        public Task<PlaytestResult?> GetAsync(Guid runId, CancellationToken ct) => Task.FromResult(Runs.GetValueOrDefault(runId));
    }

    private static Rig PassingRig()
    {
        var rig = new Rig();
        rig.Guest.Files["project.godot"] = "config"u8.ToArray();
        rig.Guest.Files["scenes/main.tscn"] = "scene"u8.ToArray();
        rig.Guest.Stdout = ["noise\nBAZAAR_STATE score=10\n", "BAZAAR_STATE level=intro\r\n"];
        return rig;
    }

    [Fact]
    public async Task Passing_run_stores_result_and_writes_one_note()
    {
        var rig = PassingRig();
        var result = await rig.Runner().RunAsync(Scenario(new PlaytestAssertion("a1", "score", "10")), CancellationToken.None);

        Assert.Equal(PlaytestStatus.Passed, result.Status);
        Assert.Equal(["godot", "--headless", "--script", "playtest/scenarios/menu-flow.gd"], rig.Guest.LastArgv);
        var page = Assert.Single(rig.Pages.Pages.Values);
        Assert.Equal($"company/memory/playtest/{result.RunId:D}.md", page.Path);
        Assert.Equal("memory", page.Type);
        Assert.Contains("PASS a1", page.Body);
        Assert.Equal(VaultPlaytestNoteWriter.DocIdFor(result.RunId), page.DocId);
    }

    [Fact]
    public async Task Note_for_the_same_run_is_written_once()
    {
        var rig = PassingRig();
        var writer = new VaultPlaytestNoteWriter(rig.Pages, rig.Settings);
        var request = new PlaytestNoteRequest(Guid.NewGuid(), "s", PlaytestStatus.Passed, new Dictionary<string, string> { ["k"] = "v" }, [], false);
        await writer.WriteNotesAsync(request, CancellationToken.None);
        await writer.WriteNotesAsync(request, CancellationToken.None);
        Assert.Single(rig.Pages.Pages);
        Assert.Equal(1, rig.Pages.Commits);
    }

    [Fact]
    public async Task Crash_exit_code_is_a_host_failure()
    {
        var rig = PassingRig();
        rig.Guest.ExitCode = 139;
        var result = await rig.Runner().RunAsync(Scenario(), CancellationToken.None);
        Assert.Equal(PlaytestStatus.HostFailed, result.Status);
        Assert.Empty(rig.Pages.Pages);
    }

    [Fact]
    public async Task Hung_scenario_times_out()
    {
        var rig = PassingRig();
        rig.Guest.Hang = true;
        var scenario = Scenario() with { Timeout = TimeSpan.FromSeconds(1) };
        var result = await rig.Runner().RunAsync(scenario, CancellationToken.None);
        Assert.Equal(PlaytestStatus.TimedOut, result.Status);
    }

    [Fact]
    public async Task Guest_side_timeout_is_a_timeout()
    {
        var rig = PassingRig();
        rig.Guest.TimedOut = true;
        var result = await rig.Runner().RunAsync(Scenario(), CancellationToken.None);
        Assert.Equal(PlaytestStatus.TimedOut, result.Status);
    }

    [Fact]
    public async Task Oversized_output_kills_the_process_and_fails_the_run()
    {
        var rig = new Rig { Settings = new PlaytestHostSettings { MaxOutputBytes = 2048 } };
        rig.Guest.Files["project.godot"] = "x"u8.ToArray();
        rig.Guest.Stdout = [new string('a', 1500), new string('b', 1500)];
        var result = await rig.Runner().RunAsync(Scenario(), CancellationToken.None);
        Assert.Equal(PlaytestStatus.HostFailed, result.Status);
        Assert.True(rig.Guest.Killed);
    }

    [Theory]
    [InlineData("BAZAAR_STATE a=1\nBAZAAR_STATE a=2")]
    [InlineData("BAZAAR_STATE bad key=1")]
    [InlineData("BAZAAR_STATE =1")]
    [InlineData("BAZAAR_STATE novalue")]
    public void Malformed_state_lines_are_refused(string stdout) =>
        Assert.Throws<PlaytestHostException>(() => StateDumpParser.Parse(stdout));

    [Fact]
    public void Oversized_value_is_refused() =>
        Assert.Throws<PlaytestHostException>(() => StateDumpParser.Parse("BAZAAR_STATE k=" + new string('v', StateDumpParser.MaxValueLength + 1)));

    [Fact]
    public void Dump_is_independent_of_line_order() =>
        Assert.Equal(
            StateDumpParser.Parse("BAZAAR_STATE a=1\nBAZAAR_STATE b=2").ContentHash(),
            StateDumpParser.Parse("BAZAAR_STATE b=2\nignored\nBAZAAR_STATE a=1").ContentHash());

    [Fact]
    public async Task Unsafe_scenario_id_is_refused_before_anything_runs()
    {
        var rig = PassingRig();
        var scenario = Scenario() with { ScenarioId = "../../etc/x" };
        var result = await rig.Runner().RunAsync(scenario, CancellationToken.None);
        Assert.Equal(PlaytestStatus.HostFailed, result.Status);
        Assert.Null(rig.Guest.LastArgv);
    }

    [Fact]
    public async Task Weak_guest_profile_is_rejected_before_the_guest_is_touched()
    {
        var rig = PassingRig();
        var result = await rig.Runner(new HostProfile(NoSecrets: true, EgressDenied: false)).RunAsync(Scenario(), CancellationToken.None);
        Assert.Equal(PlaytestStatus.ProfileRejected, result.Status);
        Assert.Null(rig.Guest.LastArgv);
    }

    [Fact]
    public async Task Hash_is_stable_and_independent_of_listing_order()
    {
        var rig = PassingRig();
        var hasher = new GuestProjectHasher(new FakeProvider(rig.Guest), rig.Settings);
        var a = await hasher.HashAsync("b", CancellationToken.None);
        var b = await hasher.HashAsync("b", CancellationToken.None);
        Assert.Equal(a, b);
        Assert.Matches("^[0-9a-f]{64}$", a);
    }

    [Fact]
    public async Task Hash_changes_when_content_changes_and_ignores_ignored_names()
    {
        var rig = PassingRig();
        rig.Guest.Files[".godot/cache.bin"] = [1];
        rig.Guest.Files["notes.tmp"] = [1];
        var hasher = new GuestProjectHasher(new FakeProvider(rig.Guest), rig.Settings);
        var before = await hasher.HashAsync("b", CancellationToken.None);

        rig.Guest.Files[".godot/cache.bin"] = [2, 3];
        rig.Guest.Files["notes.tmp"] = [9];
        Assert.Equal(before, await hasher.HashAsync("b", CancellationToken.None));

        rig.Guest.Files["scenes/main.tscn"] = "edited"u8.ToArray();
        Assert.NotEqual(before, await hasher.HashAsync("b", CancellationToken.None));
    }

    [Fact]
    public async Task Run_that_edits_a_project_file_is_marked_project_changed()
    {
        var rig = PassingRig();
        rig.Guest.Stdout = ["BAZAAR_STATE score=10\n"];
        var guest = rig.Guest;
        var provider = new MutatingProvider(guest);
        var runner = new PlaytestRunner(
            new GuestEngineHeadlessHost(provider, rig.Settings),
            new GuestProjectHasher(provider, rig.Settings),
            new VaultPlaytestNoteWriter(rig.Pages, rig.Settings),
            rig.Store,
            new PlaytestSettings());
        var result = await runner.RunAsync(Scenario(), CancellationToken.None);
        Assert.Equal(PlaytestStatus.ProjectChanged, result.Status);
    }

    private sealed class MutatingProvider(FakeGuest guest) : IPlaytestGuestProvider
    {
        public HostProfile Profile => HostProfile.Required;
        public Task<IPlaytestGuest> GetGuestAsync(string buildRef, CancellationToken ct) => Task.FromResult<IPlaytestGuest>(new MutatingGuest(guest));
    }

    private sealed class MutatingGuest(FakeGuest inner) : IPlaytestGuest
    {
        public async Task<PlaytestGuestExecResult> ExecAsync(IReadOnlyList<string> argv, TimeSpan timeout, Func<string, bool> onStdout, CancellationToken ct)
        {
            var r = await inner.ExecAsync(argv, timeout, onStdout, ct);
            inner.Files["scenes/main.tscn"] = "mutated by the game"u8.ToArray();
            return r;
        }

        public Task<IReadOnlyList<PlaytestGuestEntry>> ListAsync(string d, CancellationToken ct) => inner.ListAsync(d, ct);
        public Task<Stream> OpenReadAsync(string p, CancellationToken ct) => inner.OpenReadAsync(p, ct);
    }

    [Fact]
    public async Task Tree_over_the_file_cap_is_refused_not_partially_hashed()
    {
        var rig = new Rig { Settings = new PlaytestHostSettings { MaxHashedFiles = 1 } };
        rig.Guest.Files["a"] = [1];
        rig.Guest.Files["b"] = [2];
        var hasher = new GuestProjectHasher(new FakeProvider(rig.Guest), rig.Settings);
        await Assert.ThrowsAsync<PlaytestHostException>(() => hasher.HashAsync("b", CancellationToken.None));
    }

    [Fact]
    public void Note_renders_untrusted_values_as_inert_text()
    {
        var request = new PlaytestNoteRequest(
            Guid.NewGuid(), "s", PlaytestStatus.AssertionsFailed,
            new Dictionary<string, string> { ["k"] = "```\n# heading\u0007 [[link]]" },
            [new AssertionResult("a", false, "`x`")], false);
        var body = PlaytestNoteRenderer.Render(request);
        Assert.DoesNotContain('\u0007', body);
        Assert.DoesNotContain("```\n#", body);
        Assert.Equal(1, body.Split("````text").Length - 1);
    }

    [Fact]
    public async Task Component_replaces_the_fail_closed_ports_and_degrades_without_a_guest_provider()
    {
        var services = new ServiceCollection();
        PlaytestComponent.AddBazaarPlaytest(services);
        PlaytestHostComponent.AddBazaarPlaytestHost(services);
        await using var sp = services.BuildServiceProvider();

        var host = sp.GetRequiredService<IEngineHeadlessHost>();
        Assert.IsType<GuestEngineHeadlessHost>(host);
        Assert.False(host.RequiredProfile.Satisfies(HostProfile.Required));
        Assert.IsType<GuestProjectHasher>(sp.GetRequiredService<IProjectHasher>());
        // No Vault writer: the note is skipped, not an exception.
        await sp.GetRequiredService<IPlaytestNoteWriter>().WriteNotesAsync(
            new PlaytestNoteRequest(Guid.NewGuid(), "s", PlaytestStatus.Passed, new Dictionary<string, string>(), [], false), CancellationToken.None);
    }

    [Fact]
    public void Component_manifest_is_valid_and_binds_when_the_guest_and_vault_exist()
    {
        var m = new PlaytestHostComponent().Manifest;
        Assert.Equal("playtest-host", m.Id);
        Assert.Contains("playtest", m.DependsOn);

        var services = new ServiceCollection();
        var guest = new FakeGuest();
        services.AddSingleton<IPlaytestGuestProvider>(new FakeProvider(guest));
        services.AddSingleton<IVaultPageWriter>(new RecordingPageWriter());
        PlaytestComponent.AddBazaarPlaytest(services);
        new PlaytestHostComponent().AddServices(services, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Playtest:Host:GodotBinary"] = "/opt/godot",
            ["Bazaar:Playtest:Host:HashIgnore:0"] = ".git/",
        }).Build());
        using var sp = services.BuildServiceProvider();
        Assert.IsType<VaultPlaytestNoteWriter>(sp.GetRequiredService<IPlaytestNoteWriter>());
        Assert.True(sp.GetRequiredService<IEngineHeadlessHost>().RequiredProfile.Satisfies(HostProfile.Required));
        Assert.Equal("/opt/godot", sp.GetRequiredService<PlaytestHostSettings>().GodotBinary);
    }

    [Fact]
    public void Invalid_settings_are_refused()
    {
        Assert.Throws<ArgumentException>(() => new PlaytestHostSettings { NotePrefix = "/abs/" }.Validated());
        Assert.Throws<ArgumentException>(() => new PlaytestHostSettings { ScenarioDirectory = "../x" }.Validated());
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlaytestHostSettings { MaxOutputBytes = 1 }.Validated());
    }
}
