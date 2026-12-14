using System.Diagnostics;
using System.Text;

namespace Bazaar.Server.DataVolume.Linux.Tests;

/// <summary>The volume command runner is bounded (weekly audit 2026-12-14, W7): a hung tool is killed at its limit, a flood is cut, and stdin bytes arrive unchanged.</summary>
public sealed class ProcessCommandRunnerLimitsTests
{
    [Fact]
    public async Task A_hung_tool_is_killed_at_its_limit_and_returns_a_failure_with_no_stdout()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tool is a shell command.");
        var runner = new ProcessCommandRunner(new Bazaar.Server.Processes.BoundedProcessOptions(TimeSpan.FromSeconds(1), 4096));
        var watch = Stopwatch.StartNew();

        var result = await runner.RunAsync("sh", ["-c", "echo partial; sleep 60"], ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken);

        Assert.Equal(-1, result.ExitCode);
        Assert.Equal(string.Empty, result.StandardOutput);
        Assert.Contains("limit and was killed", result.StandardError, StringComparison.Ordinal);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task A_tool_that_floods_output_is_killed_and_returns_a_failure_with_no_stdout()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tool is a shell command.");
        var runner = new ProcessCommandRunner(new Bazaar.Server.Processes.BoundedProcessOptions(TimeSpan.FromMinutes(1), 4096));

        var result = await runner.RunAsync("sh", ["-c", "yes flood"], ReadOnlyMemory<byte>.Empty, TestContext.Current.CancellationToken);

        Assert.Equal(-1, result.ExitCode);
        Assert.Equal(string.Empty, result.StandardOutput);
        Assert.Contains("more than 4096 characters", result.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Binary_stdin_reaches_the_tool_unchanged_and_a_normal_exit_is_returned()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tool is a shell command.");
        var runner = new ProcessCommandRunner();
        byte[] key = Encoding.UTF8.GetBytes("volume-key-0123");

        var result = await runner.RunAsync("cat", [], key, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("volume-key-0123", result.StandardOutput);
    }
}
