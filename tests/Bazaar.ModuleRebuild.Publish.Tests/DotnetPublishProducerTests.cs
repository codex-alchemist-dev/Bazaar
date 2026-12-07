using System.Text;
using Bazaar.InstalledModules;
using Xunit;

namespace Bazaar.ModuleRebuild.Publish.Tests;

public sealed class DotnetPublishProducerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("publish").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class Installed(string? rendered, params string[] problems) : IInstalledModules
    {
        public IReadOnlyList<InstalledModuleInfo> List() => [];

        public InstalledChangePreview Preview(string moduleId, bool enable) => throw new NotSupportedException();

        public Task<InstalledChangeResult> SetEnabledAsync(string actor, string moduleId, bool enable, long expectedRevision, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<InstalledChangeResult> ApplySelectionAsync(string actor, IReadOnlyCollection<string> selectedModuleIds, CancellationToken ct = default) => throw new NotSupportedException();

        public string? RenderSelection(IReadOnlyCollection<string> selectedModuleIds, out IReadOnlyList<string> found)
        {
            found = problems;
            return rendered;
        }
    }

    private sealed class Runner(int exit, Action<string>? onRun = null, bool timedOut = false) : IProcessRunner
    {
        public List<string> Args { get; } = [];

        public TimeSpan? Limit { get; private set; }

        public Task<ProcessRunResult> RunAsync(string fileName, IReadOnlyList<string> arguments, string workingDirectory, TimeSpan timeout, CancellationToken ct)
        {
            Args.AddRange(arguments);
            Limit = timeout;
            onRun?.Invoke(arguments[Args.Count - arguments.Count + arguments.ToList().IndexOf("-o") + 1]);
            return Task.FromResult(new ProcessRunResult(timedOut ? -1 : exit, exit == 0 && !timedOut ? "ok" : "error CS1", timedOut));
        }
    }

    private DotnetPublishProducer Producer(Installed installed, Runner runner) =>
        new(new DotnetPublishOptions(Path.Combine(_root, "Host.csproj"), Path.Combine(_root, "work"), Version: "1.2.3"), installed, runner);

    [Fact]
    public async Task Publishes_reads_every_file_and_adds_the_install_set()
    {
        var runner = new Runner(0, output =>
        {
            Directory.CreateDirectory(Path.Combine(output, "sub"));
            File.WriteAllText(Path.Combine(output, "Host.dll"), "dll");
            File.WriteAllText(Path.Combine(output, "sub", "a.json"), "{}");
        });

        var artifact = await Producer(new Installed("{\"revision\":1}"), runner).BuildAsync(new RebuildRequest("b-1", 4, ["core"]), TestContext.Current.CancellationToken);

        Assert.Equal(("1.2.3", "b-1"), (artifact.Version, artifact.BuildId));
        Assert.Equal(["Host.dll", "installed-modules.json", "sub/a.json"], artifact.Files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("{\"revision\":1}", Encoding.UTF8.GetString(artifact.Files["installed-modules.json"].Span));
        Assert.Contains("publish", runner.Args);
    }

    [Fact]
    public async Task An_invalid_selection_fails_before_any_build_runs()
    {
        var runner = new Runner(0);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Producer(new Installed(null, "b->a"), runner).BuildAsync(new RebuildRequest("b-1", 4, ["b"]), TestContext.Current.CancellationToken));
        Assert.Contains("b->a", ex.Message);
        Assert.Empty(runner.Args);
    }

    [Fact]
    public async Task A_failed_publish_throws_with_the_tail_of_the_log()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Producer(new Installed("{}"), new Runner(1)).BuildAsync(new RebuildRequest("b-1", 4, []), TestContext.Current.CancellationToken));
        Assert.Contains("exit code 1", ex.Message);
    }

    [Fact]
    public async Task A_build_id_that_could_escape_the_work_folder_is_refused()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Producer(new Installed("{}"), new Runner(0)).BuildAsync(new RebuildRequest("../x", 4, []), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_timed_out_publish_is_a_typed_failure_and_carries_the_configured_limit()
    {
        var runner = new Runner(0, timedOut: true);
        var producer = new DotnetPublishProducer(
            new DotnetPublishOptions(Path.Combine(_root, "Host.csproj"), Path.Combine(_root, "work"), Timeout: TimeSpan.FromSeconds(90)), new Installed("{}"), runner);

        var ex = await Assert.ThrowsAsync<BuildTimedOutException>(() => producer.BuildAsync(new RebuildRequest("b-1", 4, []), TestContext.Current.CancellationToken));

        Assert.Equal(TimeSpan.FromSeconds(90), ex.Limit);
        Assert.Equal(TimeSpan.FromSeconds(90), runner.Limit);
    }

    [Fact]
    public async Task Without_a_configured_limit_the_publish_gets_the_thirty_minute_default()
    {
        var runner = new Runner(0, output => File.WriteAllText(Path.Combine(output, "a.dll"), "x"));
        await Producer(new Installed("{}"), runner).BuildAsync(new RebuildRequest("b-1", 4, []), TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.FromMinutes(30), runner.Limit);
    }
}
