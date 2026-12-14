using System.Diagnostics;
using Bazaar.Server.Processes;

namespace Bazaar.Components.ManagedPostgres.Tests;

/// <summary>PostgreSQL tools run through the bounded runner (weekly audit 2026-12-14, W7): a hung tool is killed with its children, a flood is cut, and both fail typed.</summary>
public sealed class ProcessPostgresCommandRunnerLimitsTests
{
    [Fact]
    public async Task A_hung_tool_is_killed_at_its_limit_with_its_children()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tool is a shell script.");
        var pidFile = Path.Combine(Path.GetTempPath(), "pg-child-" + Guid.NewGuid().ToString("N"));
        try
        {
            var runner = new ProcessPostgresCommandRunner(_ => null, new BoundedProcessOptions(TimeSpan.FromSeconds(1), 4096));
            var watch = Stopwatch.StartNew();

            var error = await Assert.ThrowsAsync<PostgresProcessException>(() => runner.RunAsync(
                "sh", ["-c", $"sleep 60 & echo $! > '{pidFile}'; wait"], TestContext.Current.CancellationToken));

            Assert.Contains("limit and was killed", error.Message, StringComparison.Ordinal);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));
            var stat = Path.Combine("/proc", File.ReadAllText(pidFile).Trim(), "stat");
            Assert.True(!File.Exists(stat) || File.ReadAllText(stat).Contains(") Z ", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(pidFile);
        }
    }

    [Fact]
    public async Task A_tool_that_floods_output_is_killed_and_reported_over_the_cap()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tool is a shell command.");
        var runner = new ProcessPostgresCommandRunner(_ => null, new BoundedProcessOptions(TimeSpan.FromMinutes(1), 4096));

        var error = await Assert.ThrowsAsync<PostgresProcessException>(() => runner.RunAsync(
            "sh", ["-c", "yes flood-flood-flood"], TestContext.Current.CancellationToken));

        Assert.Contains("more than 4096 characters", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_normal_tool_returns_its_exit_code_and_output()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tool is a shell command.");
        var runner = new ProcessPostgresCommandRunner(_ => null);

        var result = await runner.RunAsync("sh", ["-c", "echo ok; exit 4"], TestContext.Current.CancellationToken);

        Assert.Equal(4, result.ExitCode);
        Assert.Contains("ok", result.Output, StringComparison.Ordinal);
    }
}
