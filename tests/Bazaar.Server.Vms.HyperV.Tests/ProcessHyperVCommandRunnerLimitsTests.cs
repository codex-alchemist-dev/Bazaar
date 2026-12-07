using Bazaar.Server.Processes;
using Bazaar.Server.Vms.HyperV.PowerShell;

namespace Bazaar.Server.Vms.HyperV.Tests;

/// <summary>The real runner, pointed at /bin/sh, against hung and noisy children.</summary>
public sealed class ProcessHyperVCommandRunnerLimitsTests
{
    private static void RequireShell() => Assert.SkipWhen(OperatingSystem.IsWindows(), "These tests drive /bin/sh.");

    [Fact]
    public async Task A_call_past_its_time_limit_is_killed_and_throws_a_typed_timeout()
    {
        RequireShell();
        var runner = new ProcessHyperVCommandRunner("/bin/sh", new BoundedProcessOptions(TimeSpan.FromMilliseconds(400), 1024));

        var ex = await Assert.ThrowsAsync<HyperVCommandException>(() => runner.RunAsync(["-c", "sleep 60"], TestContext.Current.CancellationToken));

        Assert.True(ex.TimedOut);
        Assert.False(ex.OutputExceeded);
    }

    [Fact]
    public async Task A_call_that_floods_output_is_killed_and_throws_instead_of_returning_a_cut_listing()
    {
        RequireShell();
        var runner = new ProcessHyperVCommandRunner("/bin/sh", new BoundedProcessOptions(TimeSpan.FromSeconds(60), 2048));

        var ex = await Assert.ThrowsAsync<HyperVCommandException>(() => runner.RunAsync(["-c", "yes aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"], TestContext.Current.CancellationToken));

        Assert.True(ex.OutputExceeded);
    }

    [Fact]
    public async Task A_cancelled_call_still_throws_cancellation_and_a_normal_call_returns_its_result()
    {
        RequireShell();
        var runner = new ProcessHyperVCommandRunner("/bin/sh");
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(["-c", "sleep 60"], cts.Token));

        var ok = await runner.RunAsync(["-c", "echo fine; echo bad 1>&2; exit 2"], TestContext.Current.CancellationToken);
        Assert.Equal(2, ok.ExitCode);
        Assert.Equal("fine", ok.StandardOutput.Trim());
        Assert.Equal("bad", ok.StandardError.Trim());
    }

    [Fact]
    public async Task A_command_that_hangs_in_a_grandchild_does_not_outlive_the_call()
    {
        RequireShell();
        var marker = Path.Combine(Path.GetTempPath(), "hv-tree-" + Guid.NewGuid().ToString("N"));
        try
        {
            var runner = new ProcessHyperVCommandRunner("/bin/sh", new BoundedProcessOptions(TimeSpan.FromMilliseconds(300), 1024));
            await Assert.ThrowsAsync<HyperVCommandException>(() => runner.RunAsync(["-c", $"(sleep 1.5; echo late > '{marker}') & wait"], TestContext.Current.CancellationToken));
            await Task.Delay(2500, TestContext.Current.CancellationToken);
            Assert.False(File.Exists(marker));
        }
        finally
        {
            File.Delete(marker);
        }
    }

    [Fact]
    public void The_shipped_limits_are_finite_and_the_factory_reads_overrides()
    {
        Assert.Equal(TimeSpan.FromMinutes(15), ProcessHyperVCommandRunner.DefaultLimits.Validated().Timeout);
        var read = BoundedProcessOptions.FromSettings("00:01:00", "1000", ProcessHyperVCommandRunner.DefaultLimits);
        Assert.Equal((TimeSpan.FromMinutes(1), 1000), (read.Timeout, read.MaxOutputChars));
    }
}
