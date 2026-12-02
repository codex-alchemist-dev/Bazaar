using Bazaar.CompanyIdentity;
using Bazaar.ModuleRebuild;
using Bazaar.Server.CompanyBuild;
using Bazaar.Server.CompanyBuild.Abstractions;
using Cdax.Core;
using Xunit;

namespace Bazaar.ModuleRebuild.Clients.Tests;

public sealed class CompanyBuildClientRebuildTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "clients-" + Guid.NewGuid().ToString("N"));

    public CompanyBuildClientRebuildTests() => Directory.CreateDirectory(Path.Combine(_root, "src"));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static ComponentManifest Module(string id) => new(id, "1.0.0", ComponentKind.Feature, DependsOn: [], Provides: []);

    private CompanyBuildClientRebuild Create(Func<CompanyBuildTarget, string, CancellationToken, Task> step, params string[] targetIds)
    {
        var identity = CompanyServerIdentity.Create(new Uri("https://example.test"), new string('a', 64));
        var layout = new CompanyBuildOutputLayout(Path.Combine(_root, "out"), "acme");
        var targets = targetIds.Select(id => new CompanyBuildTarget(id, Path.Combine(_root, id + ".csproj"))).ToArray();
        var options = new ClientRebuildOptions(_root, Path.Combine(_root, "src"), targets, MaxAttempts: 1);
        return new CompanyBuildClientRebuild([Module("a"), Module("b")], identity, layout, options, step);
    }

    [Fact]
    public async Task Builds_every_target_for_the_selection()
    {
        var built = new List<string>();
        var rebuild = Create((t, dir, _) => { built.Add(t.Id); File.WriteAllText(Path.Combine(dir, "x"), "x"); return Task.CompletedTask; }, "win", "lin");

        var result = await rebuild.RebuildAsync(new RebuildRequest("b1", 1, ["a"]), TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Summary);
        Assert.Equal(["win", "lin"], built);
    }

    [Fact]
    public async Task A_failed_target_fails_the_step_and_names_it()
    {
        var rebuild = Create((t, _, _) => t.Id == "lin" ? throw new InvalidOperationException("boom") : Task.CompletedTask, "win", "lin");

        var result = await rebuild.RebuildAsync(new RebuildRequest("b1", 1, ["a"]), TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains("lin", result.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_module_fails_the_step_without_throwing()
    {
        var rebuild = Create((_, _, _) => Task.CompletedTask, "win");

        var result = await rebuild.RebuildAsync(new RebuildRequest("b1", 1, ["nope"]), TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains("nope", result.Summary, StringComparison.Ordinal);
    }
}
