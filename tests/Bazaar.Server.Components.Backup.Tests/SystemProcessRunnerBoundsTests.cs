using System.Diagnostics;
using Bazaar.Server.Components.Backup.Processes;

namespace Bazaar.Server.Components.Backup.Tests;

/// <summary>Child processes are bounded (doc 33): a hung tool is killed at its time limit, output is capped, and nothing outlives the call.</summary>
public sealed class SystemProcessRunnerBoundsTests
{
    private static (string File, string[] Args) Sleep(int seconds) =>
        OperatingSystem.IsWindows()
            ? ("ping", ["-n", (seconds + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), "127.0.0.1"])
            : ("sleep", [seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)]);

    [Fact]
    public async Task A_hung_process_is_killed_at_the_time_limit_with_a_typed_result()
    {
        var runner = new SystemProcessRunner(new ProcessRunnerOptions { TimeoutSeconds = 1, KillGraceSeconds = 5 });
        var (file, args) = Sleep(120);
        var watch = Stopwatch.StartNew();

        var result = await runner.RunAsync(file, args, null, TestContext.Current.CancellationToken);

        Assert.True(result.TimedOut);
        Assert.Equal(-1, result.ExitCode);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"Took {watch.Elapsed}.");
        var failure = ProcessFailedException.From("sleep", result);
        Assert.True(failure.TimedOut);
        Assert.Contains("timed out", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cancelled_run_kills_the_process_and_rethrows()
    {
        var runner = new SystemProcessRunner(new ProcessRunnerOptions { TimeoutSeconds = 600 });
        var (file, args) = Sleep(120);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromMilliseconds(500));
        var watch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(file, args, null, cts.Token));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"Took {watch.Elapsed}.");
    }

    [Fact]
    public async Task The_whole_process_tree_dies_with_a_timed_out_parent()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var marker = Path.Combine(Path.GetTempPath(), "bazaar-tree-" + Guid.NewGuid().ToString("N"));
        var runner = new SystemProcessRunner(new ProcessRunnerOptions { TimeoutSeconds = 1 });

        // The shell starts a grandchild (a sleeping shell that would touch the marker later) and waits on it.
        var result = await runner.RunAsync(
            "sh", ["-c", $"(sleep 4; touch '{marker}') & wait"], null, TestContext.Current.CancellationToken);
        await Task.Delay(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken);

        Assert.True(result.TimedOut);
        Assert.False(File.Exists(marker), "The grandchild survived the kill.");
    }

    [Fact]
    public async Task Output_beyond_the_cap_is_cut_with_a_marker_and_the_tool_still_finishes()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var runner = new SystemProcessRunner(new ProcessRunnerOptions { OutputMaxKib = 4 });

        // About 10 MiB of output, 2,560 times the cap: memory stays at the cap and the tool is never blocked on a full pipe.
        var result = await runner.RunAsync(
            "sh", ["-c", "head -c 10485760 /dev/zero | tr '\\0' x; echo oops 1>&2"], null, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.False(result.TimedOut);
        Assert.True(result.OutputTruncated);
        Assert.EndsWith(SystemProcessRunner.TruncationMarker, result.StandardOutput, StringComparison.Ordinal);
        Assert.True(result.StandardOutput.Length <= 4096 + SystemProcessRunner.TruncationMarker.Length);
        Assert.Contains("oops", result.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_quick_tool_returns_its_output_untouched()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var result = await new SystemProcessRunner().RunAsync("sh", ["-c", "echo hello"], null, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.False(result.OutputTruncated);
        Assert.Equal("hello", result.StandardOutput.Trim());
    }
}
