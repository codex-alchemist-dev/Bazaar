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
}
