using Xunit;
using System.Diagnostics;
using Bazaar.Server.Processes;

namespace Bazaar.Server.Modules.Abstractions.Tests;

/// <summary>The shared bounded runner against real child processes: time limit, tree kill, cancel, output cap and settings parsing.</summary>
public sealed class BoundedProcessTests
{
    private static readonly BoundedProcessOptions _roomy = new(TimeSpan.FromSeconds(60), 1024 * 1024);

    [Fact]
    public async Task A_quick_run_returns_its_exit_code_and_both_streams()
    {
        ProcessTestSupport.RequireShell();
        using var process = ProcessTestSupport.Start("echo out; echo err 1>&2; exit 3");

        var result = await BoundedProcess.RunAsync(process, _roomy, TestContext.Current.CancellationToken);

        Assert.Equal(3, result.ExitCode);
        Assert.Equal("out", result.StandardOutput.Trim());
        Assert.Equal("err", result.StandardError.Trim());
        Assert.False(result.Succeeded);
        Assert.False(result.TimedOut);
        Assert.False(result.OutputExceeded);
    }

    [Fact]
    public async Task A_run_past_the_time_limit_is_killed_and_reported_as_timed_out()
    {
        ProcessTestSupport.RequireShell();
        using var process = ProcessTestSupport.Start("echo started; sleep 60");
        var watch = Stopwatch.StartNew();

        var result = await BoundedProcess.RunAsync(process, new BoundedProcessOptions(TimeSpan.FromMilliseconds(500), 1024), TestContext.Current.CancellationToken);

        Assert.True(result.TimedOut);
        Assert.False(result.OutputExceeded);
        Assert.False(result.Succeeded);
        Assert.Equal(-1, result.ExitCode);
        Assert.Contains("started", result.StandardOutput);
        Assert.True(process.HasExited);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), "the run was not cut at the limit");
    }

    [Fact]
    public async Task The_whole_process_tree_dies_with_the_timeout()
    {
        ProcessTestSupport.RequireShell();
        var marker = Path.Combine(Path.GetTempPath(), "bounded-tree-" + Guid.NewGuid().ToString("N"));
        try
        {
            // A grandchild would write the marker after 1.5 s; a tree kill at 0.3 s stops it.
            using var process = ProcessTestSupport.Start($"(sleep 1.5; echo late > '{marker}') & wait");
            var result = await BoundedProcess.RunAsync(process, new BoundedProcessOptions(TimeSpan.FromMilliseconds(300), 1024), TestContext.Current.CancellationToken);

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
        ProcessTestSupport.RequireShell();
        using var process = ProcessTestSupport.Start("sleep 60");
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BoundedProcess.RunAsync(process, _roomy, cts.Token));

        Assert.True(process.HasExited);
    }

    [Fact]
    public async Task A_run_that_writes_past_the_cap_is_killed_and_flagged_not_silently_cut()
    {
        ProcessTestSupport.RequireShell();
        using var process = ProcessTestSupport.Start("yes xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx");

        var result = await BoundedProcess.RunAsync(process, new BoundedProcessOptions(TimeSpan.FromSeconds(60), 4096), TestContext.Current.CancellationToken);

        Assert.True(result.OutputExceeded);
        Assert.False(result.TimedOut);
        Assert.False(result.Succeeded);
        Assert.True(result.StandardOutput.Length <= 4096);
        Assert.True(process.HasExited);
    }

    [Fact]
    public async Task Output_exactly_at_the_cap_is_kept_whole()
    {
        ProcessTestSupport.RequireShell();
        using var process = ProcessTestSupport.Start("printf 'abcdefghij'");

        var result = await BoundedProcess.RunAsync(process, new BoundedProcessOptions(TimeSpan.FromSeconds(30), 10), TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("abcdefghij", result.StandardOutput);
    }

    [Fact]
    public async Task Standard_input_reaches_the_process_and_is_closed()
    {
        ProcessTestSupport.RequireShell();
        using var process = ProcessTestSupport.Start("cat", redirectInput: true);

        var result = await BoundedProcess.RunAsync(process, _roomy, TestContext.Current.CancellationToken, standardInput: "hello from stdin");

        Assert.True(result.Succeeded);
        Assert.Equal("hello from stdin", result.StandardOutput);
    }

    [Fact]
    public void Settings_override_the_fallback_and_a_bad_value_never_removes_the_limit()
    {
        var fallback = new BoundedProcessOptions(TimeSpan.FromMinutes(15), 8_000);

        Assert.Equal(TimeSpan.FromMinutes(2), BoundedProcessOptions.FromSettings("00:02:00", null, fallback).Timeout);
        Assert.Equal(TimeSpan.FromSeconds(90), BoundedProcessOptions.FromSettings("90", null, fallback).Timeout);
        Assert.Equal(500, BoundedProcessOptions.FromSettings(null, "500", fallback).MaxOutputChars);
        foreach (var bad in new[] { "", "0", "-5", "soon", "00:00:00", "0.2", "99999999999" })
        {
            Assert.Equal(fallback, BoundedProcessOptions.FromSettings(bad, bad, fallback));
        }
    }

    [Fact]
    public void A_non_positive_limit_is_refused_instead_of_meaning_unlimited()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BoundedProcessOptions(TimeSpan.Zero, 10).Validated());
        Assert.Throws<ArgumentOutOfRangeException>(() => new BoundedProcessOptions(TimeSpan.FromSeconds(1), 0).Validated());
    }
}
