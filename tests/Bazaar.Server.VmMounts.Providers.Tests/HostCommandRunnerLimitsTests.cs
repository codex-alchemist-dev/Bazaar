using Bazaar.Server.Processes;
using Bazaar.Server.VmMounts.Providers.Smb;

namespace Bazaar.Server.VmMounts.Providers.Tests;

public sealed class HostCommandRunnerLimitsTests
{
    [Fact]
    public void A_timed_out_or_over_long_run_is_never_a_success()
    {
        Assert.True(new HostCommandResult(0, "", "").Succeeded);
        Assert.False(new HostCommandResult(0, "", "", TimedOut: true).Succeeded);
        Assert.False(new HostCommandResult(0, "", "", OutputExceeded: true).Succeeded);
    }

    [Fact]
    public void The_shipped_limits_are_finite()
    {
        var limits = ProcessHostCommandRunner.DefaultLimits.Validated();
        Assert.Equal(TimeSpan.FromMinutes(2), limits.Timeout);
        Assert.Equal(256 * 1024, limits.MaxOutputChars);
    }

    [Fact]
    public async Task A_non_windows_host_refuses_to_run_the_script_without_starting_anything()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The Windows run is exercised on the owner's PC.");
        await Assert.ThrowsAsync<PlatformNotSupportedException>(
            () => new ProcessHostCommandRunner().RunAsync(new HostCommand(HostTools.PowerShell, ["-Command", "exit 0"]), TestContext.Current.CancellationToken).AsTask());
    }
}
