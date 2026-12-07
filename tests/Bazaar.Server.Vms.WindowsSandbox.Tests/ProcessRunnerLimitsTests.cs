using Bazaar.Server.Processes;
using Bazaar.Server.Vms.WindowsSandbox.WsbCli;

namespace Bazaar.Server.Vms.WindowsSandbox.Tests;

/// <summary>The wsb and hcsdiag runners, pointed at /bin/sh, against hung and noisy children.</summary>
public sealed class ProcessRunnerLimitsTests
{
    private static void RequireShell() => Assert.SkipWhen(OperatingSystem.IsWindows(), "These tests drive /bin/sh.");

    [Fact]
    public async Task A_wsb_call_past_its_time_limit_is_killed_and_throws_a_typed_timeout()
    {
        RequireShell();
        var runner = new ProcessWsbCommandRunner("/bin/sh", new BoundedProcessOptions(TimeSpan.FromMilliseconds(400), 1024));

        var ex = await Assert.ThrowsAsync<WindowsSandboxCliException>(() => runner.RunAsync(["-c", "sleep 60"], TestContext.Current.CancellationToken));

        Assert.True(ex.TimedOut);
    }

    [Fact]
    public async Task A_wsb_call_that_floods_output_is_killed_and_throws()
    {
        RequireShell();
        var runner = new ProcessWsbCommandRunner("/bin/sh", new BoundedProcessOptions(TimeSpan.FromSeconds(60), 2048));

        var ex = await Assert.ThrowsAsync<WindowsSandboxCliException>(() => runner.RunAsync(["-c", "yes aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"], TestContext.Current.CancellationToken));

        Assert.True(ex.OutputExceeded);
    }

    [Fact]
    public async Task A_wsb_call_returns_its_result_and_honours_cancel()
    {
        RequireShell();
        var runner = new ProcessWsbCommandRunner("/bin/sh");
        var ok = await runner.RunAsync(["-c", "echo fine; exit 4"], TestContext.Current.CancellationToken);
        Assert.Equal((4, "fine"), (ok.ExitCode, ok.StandardOutput.Trim()));

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(["-c", "sleep 60"], cts.Token));
    }

    [Fact]
    public async Task A_hung_hcsdiag_lookup_is_killed_and_fails_closed_with_a_typed_timeout()
    {
        RequireShell();
        // "sh -c 'sleep 60' sh list" runs the script; the trailing "list" is just a positional argument.
        var runner = new ProcessHcsDiagRunner("/bin/sh", ["-c", "sleep 60", "sh"], new BoundedProcessOptions(TimeSpan.FromMilliseconds(400), 1024));

        var ex = await Assert.ThrowsAsync<WindowsSandboxVmIdException>(() => runner.ListAsync(TestContext.Current.CancellationToken));

        Assert.True(ex.TimedOut);
    }

    [Fact]
    public async Task An_hcsdiag_lookup_that_floods_output_fails_closed_and_a_good_one_returns_its_text()
    {
        RequireShell();
        var flood = new ProcessHcsDiagRunner("/bin/sh", ["-c", "yes aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "sh"], new BoundedProcessOptions(TimeSpan.FromSeconds(60), 2048));
        var ex = await Assert.ThrowsAsync<WindowsSandboxVmIdException>(() => flood.ListAsync(TestContext.Current.CancellationToken));
        Assert.True(ex.OutputExceeded);

        var good = new ProcessHcsDiagRunner("/bin/sh", ["-c", "echo listed", "sh"]);
        Assert.Equal("listed", (await good.ListAsync(TestContext.Current.CancellationToken)).Trim());
    }

    [Fact]
    public void The_shipped_limits_are_finite()
    {
        Assert.Equal(TimeSpan.FromMinutes(5), ProcessWsbCommandRunner.DefaultLimits.Validated().Timeout);
        Assert.Equal(TimeSpan.FromMinutes(1), ProcessHcsDiagRunner.DefaultLimits.Validated().Timeout);
    }
}
