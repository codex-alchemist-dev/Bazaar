using System.Diagnostics;
using Xunit;

namespace Bazaar.ModuleRebuild.Publish.Tests;

/// <summary>The real runner against real child processes (POSIX shell): the time limit, the tree kill, the cancel and the output cap.</summary>
public sealed class SystemProcessRunnerTests
{
    private static readonly string _dir = Path.GetTempPath();

    private static void RequireShell() => Assert.SkipWhen(OperatingSystem.IsWindows(), "These tests drive /bin/sh.");

    [Fact]
    public async Task A_run_that_passes_the_limit_is_killed_and_reported_as_timed_out()
    {
        RequireShell();
        var watch = Stopwatch.StartNew();
        var result = await new SystemProcessRunner().RunAsync("/bin/sh", ["-c", "echo started; sleep 60"], _dir, TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);

        Assert.True(result.TimedOut);
        Assert.Equal(-1, result.ExitCode);
        Assert.Contains("started", result.Output);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), "the run was not cut at the limit");
    }

    [Fact]
    public async Task The_whole_process_tree_dies_with_the_timeout()
    {
        RequireShell();
        var marker = Path.Combine(Path.GetTempPath(), "tree-" + Guid.NewGuid().ToString("N"));
        try
        {
            // The child shell forks a grandchild that would write the marker after a second; a tree kill stops it.
            var result = await new SystemProcessRunner().RunAsync(
                "/bin/sh", ["-c", $"(sleep 1.5; echo late > '{marker}') & wait"], _dir, TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
            Assert.True(result.TimedOut);
            await Task.Delay(2500, TestContext.Current.CancellationToken);
            Assert.False(File.Exists(marker), "a grandchild outlived the timeout");
        }
        finally
        {
            File.Delete(marker);
        }
    }

    [Fact]
    public async Task Cancelling_kills_the_process_and_throws()
    {
        RequireShell();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new SystemProcessRunner().RunAsync("/bin/sh", ["-c", "sleep 60"], _dir, TimeSpan.FromMinutes(5), cts.Token));
    }

    [Fact]
    public async Task Output_is_capped_to_its_tail_and_the_program_still_finishes()
    {
        RequireShell();
        // About 400 KiB written, 1 KiB kept: the tail (the last line) survives and the front is dropped.
        var result = await new SystemProcessRunner(outputMaxKib: 1).RunAsync(
            "/bin/sh", ["-c", "i=0; while [ $i -lt 8000 ]; do echo line-$i-xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx; i=$((i+1)); done; echo THE-END"], _dir, TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        Assert.False(result.TimedOut);
        Assert.Equal(0, result.ExitCode);
        Assert.True(result.OutputTruncated);
        Assert.StartsWith(SystemProcessRunner.TruncationMarker, result.Output, StringComparison.Ordinal);
        Assert.Contains("THE-END", result.Output);
        Assert.DoesNotContain("line-0-", result.Output);
        Assert.True(result.Output.Length < 2048);
    }

    [Fact]
    public async Task A_quick_program_returns_its_exit_code_and_output()
    {
        RequireShell();
        var result = await new SystemProcessRunner().RunAsync("/bin/sh", ["-c", "echo hi; echo oops 1>&2; exit 3"], _dir, TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(3, result.ExitCode);
        Assert.False(result.TimedOut);
        Assert.Contains("hi", result.Output);
        Assert.Contains("oops", result.Output);
    }
}
