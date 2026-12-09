using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Bazaar.InstalledModules.Tests;

public sealed class InstalledModulesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("installed-modules").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static ComponentManifest M(string id, ComponentKind kind = ComponentKind.Feature, string[]? dep = null, string[]? soft = null, bool def = true) =>
        new(id, "1.0.0", kind, dep ?? [], [], soft, def);

    private InstalledModulesService Service(params ComponentManifest[] m) =>
        new(m, new InstalledModulesFile(Path.Combine(_dir, InstalledModulesFile.FileName)));

    [Fact]
    public async Task Uninstall_turns_off_and_survives_a_reread_and_feeds_the_host_enable_key()
    {
        var svc = Service(M("core", ComponentKind.Kernel), M("lucky"));
        var r = await svc.SetEnabledAsync("user:dom", "lucky", false, 0, TestContext.Current.CancellationToken);
        Assert.True(r.Committed);
        Assert.True(r.RestartRequired);
        var config = new ConfigurationBuilder()
            .AddInstalledModules(new InstalledModulesFile(Path.Combine(_dir, InstalledModulesFile.FileName))).Build();
        Assert.False(CdaxModuleRegistration.IsEnabled(config, "lucky"));
        Assert.True(CdaxModuleRegistration.IsEnabled(config, "core"));
    }

    [Fact]
    public async Task Uninstall_then_reinstall_leaves_no_trace_and_the_module_is_on_again()
    {
        // BAZAAR-COMPONENTS section 3 (uninstall keeps data, reinstall is the same switch): the file holds only differences from the manifest.
        var path = Path.Combine(_dir, InstalledModulesFile.FileName);
        var svc = Service(M("core", ComponentKind.Kernel), M("lucky"), M("dependent", soft: ["lucky"]));
        var ct = TestContext.Current.CancellationToken;
        var off = await svc.SetEnabledAsync("user:dom", "lucky", false, 0, ct);
        Assert.True(off.Committed);
        Assert.False(svc.List().Single(m => m.Id == "lucky").Enabled);
        Assert.Contains("lucky", File.ReadAllText(path));

        var on = await svc.SetEnabledAsync("user:dom", "lucky", true, off.Revision, ct);
        Assert.True(on.Committed);
        Assert.True(svc.List().Single(m => m.Id == "lucky").Enabled);
        Assert.DoesNotContain("lucky", File.ReadAllText(path));
        var config = new ConfigurationBuilder().AddInstalledModules(new InstalledModulesFile(path)).Build();
        Assert.True(CdaxModuleRegistration.IsEnabled(config, "lucky"));
        Assert.True(CdaxModuleRegistration.IsEnabled(config, "dependent"));
    }

    [Fact]
    public async Task Hard_dependents_block_and_soft_dependents_only_degrade()
    {
        var svc = Service(M("a"), M("hard", dep: ["a"]), M("soft", soft: ["a"]));
        var p = svc.Preview("a", false);
        Assert.False(p.Allowed);
        Assert.Equal(["hard"], p.Blockers);
        Assert.Equal(["soft"], p.Degraded);
        Assert.False((await svc.SetEnabledAsync("user:dom", "a", false, 0, TestContext.Current.CancellationToken)).Committed);
        Assert.True((await svc.SetEnabledAsync("user:dom", "hard", false, 0, TestContext.Current.CancellationToken)).Committed);
        Assert.True(svc.Preview("a", false).Allowed);
    }

    [Fact]
    public async Task Kernel_cannot_be_switched_off_and_stale_revision_commits_nothing()
    {
        var svc = Service(M("core", ComponentKind.Kernel), M("x"));
        Assert.Equal("kernel", svc.Preview("core", false).Reason);
        Assert.False((await svc.SetEnabledAsync("user:dom", "x", false, 5, TestContext.Current.CancellationToken)).Committed);
        Assert.True(svc.List().Single(i => i.Id == "x").Enabled);
    }

    [Fact]
    public async Task Optional_module_is_off_by_default_and_choice_matching_default_is_not_stored()
    {
        var svc = Service(M("opt", def: false));
        Assert.False(svc.List().Single().Enabled);
        Assert.True((await svc.SetEnabledAsync("user:dom", "opt", true, 0, TestContext.Current.CancellationToken)).Committed);
        Assert.True(svc.List().Single().Explicit);
        Assert.True((await svc.SetEnabledAsync("user:dom", "opt", false, 1, TestContext.Current.CancellationToken)).Committed);
        Assert.False(svc.List().Single().Explicit);
    }

    [Fact]
    public async Task Selection_writes_only_the_differences_and_refuses_a_missing_hard_dependency()
    {
        var svc = Service(M("core", ComponentKind.Kernel), M("a"), M("b", dep: ["a"]), M("opt", def: false));
        var bad = await svc.ApplySelectionAsync("user:dom", ["core", "b"], TestContext.Current.CancellationToken);
        Assert.False(bad.Committed);
        Assert.Contains("b->a", bad.Preview.Blockers);

        var ok = await svc.ApplySelectionAsync("user:dom", ["core", "a", "opt"], TestContext.Current.CancellationToken);
        Assert.True(ok.Committed);
        Assert.Equal(["b"], svc.List().Where(i => i.Explicit && !i.Enabled).Select(i => i.Id));
        Assert.True(svc.List().Single(i => i.Id == "opt").Enabled);

        var again = await svc.ApplySelectionAsync("user:dom", ["core", "a", "opt"], TestContext.Current.CancellationToken);
        Assert.True(again.Committed);
        Assert.False(again.RestartRequired);
    }

    private sealed class Gate(Func<string?> refusal) : IInstalledModulesGate
    {
        public string? Refusal() => refusal();
    }

    [Fact]
    public async Task A_blocking_gate_commits_nothing_and_the_preview_says_why_then_changes_resume_when_it_opens()
    {
        string? reason = "kodo_incident_freeze";
        var svc = new InstalledModulesService(
            [M("core", ComponentKind.Kernel), M("lucky")],
            new InstalledModulesFile(Path.Combine(_dir, InstalledModulesFile.FileName)),
            gates: [new Gate(() => reason)]);

        var held = await svc.SetEnabledAsync("user:dom", "lucky", false, 0, TestContext.Current.CancellationToken);
        Assert.False(held.Committed);
        Assert.Equal("kodo_incident_freeze", held.Preview.Reason);
        Assert.False(svc.Preview("lucky", false).Allowed);
        Assert.False((await svc.ApplySelectionAsync("user:dom", ["core"], TestContext.Current.CancellationToken)).Committed);
        Assert.True(svc.List().Single(i => i.Id == "lucky").Enabled);

        reason = null;
        Assert.True((await svc.SetEnabledAsync("user:dom", "lucky", false, 0, TestContext.Current.CancellationToken)).Committed);
    }

    [Fact]
    public void RenderSelection_returns_the_file_text_without_writing_and_refuses_an_invalid_selection()
    {
        var svc = Service(M("core", ComponentKind.Kernel), M("a"), M("b", dep: ["a"]));
        var text = svc.RenderSelection(["core", "a"], out var problems);
        Assert.Empty(problems);
        Assert.Contains("\"b\": false", text);
        Assert.False(File.Exists(Path.Combine(_dir, InstalledModulesFile.FileName)));

        Assert.Null(svc.RenderSelection(["core", "b"], out var bad));
        Assert.Contains("b->a", bad);
    }

    [Fact]
    public async Task An_empty_selection_is_refused_and_writes_nothing()
    {
        var svc = Service(M("a"), M("opt", def: false));

        var result = await svc.ApplySelectionAsync("user:dom", [], TestContext.Current.CancellationToken);

        Assert.False(result.Committed);
        Assert.Contains("The selection is empty.", result.Preview.Blockers);
        Assert.False(File.Exists(Path.Combine(_dir, InstalledModulesFile.FileName)));
        Assert.Null(svc.RenderSelection([], out var problems));
        Assert.NotEmpty(problems);
    }
}
