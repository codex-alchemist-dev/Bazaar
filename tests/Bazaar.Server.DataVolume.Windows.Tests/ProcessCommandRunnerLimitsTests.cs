using System.Diagnostics;
using Bazaar.Server.DataVolume.Windows;
using Bazaar.Server.Processes;

namespace Bazaar.Server.DataVolume.Windows.Tests;

/// <summary>The production Windows command runner against a real allow-listed tool: the time limit and the output cap (docs/design/16).</summary>
public sealed class ProcessCommandRunnerLimitsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_tool_past_its_time_limit_is_stopped_and_reported_as_timed_out()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Runs the Windows PowerShell host.");
        var runner = new ProcessCommandRunner(new BoundedProcessOptions(TimeSpan.FromSeconds(2), 64 * 1024));
        var watch = Stopwatch.StartNew();

        var error = await Assert.ThrowsAsync<CommandLimitExceededException>(() => runner.RunAsync(
            new CommandSpec(SystemTools.PowerShell, ["-NoProfile", "-Command", "Start-Sleep -Seconds 120"]),
            Ct).AsTask());

        Assert.True(error.TimedOut);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), "The limit must fire near its time, not wait for the tool.");
    }

    [Fact]
    public async Task A_tool_that_writes_past_the_output_cap_is_stopped_and_reported_as_output_exceeded()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Runs the Windows PowerShell host.");
        var runner = new ProcessCommandRunner(new BoundedProcessOptions(TimeSpan.FromMinutes(2), 1000));

        var error = await Assert.ThrowsAsync<CommandLimitExceededException>(() => runner.RunAsync(
            new CommandSpec(SystemTools.PowerShell, ["-NoProfile", "-Command", "[Console]::Out.Write('a' * 200000)"]),
            Ct).AsTask());

        Assert.False(error.TimedOut);
    }

    [Fact]
    public async Task A_quick_tool_returns_its_exit_code_and_its_stdin_text()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Runs the Windows PowerShell host.");
        var runner = new ProcessCommandRunner(new BoundedProcessOptions(TimeSpan.FromMinutes(2), 64 * 1024));

        var result = await runner.RunAsync(
            new CommandSpec(SystemTools.PowerShell, ["-NoProfile", "-Command", "$x = [Console]::In.ReadToEnd(); [Console]::Out.Write($x); exit 3"], "hello"),
            Ct);

        Assert.Equal(3, result.ExitCode);
        Assert.Equal("hello", result.StandardOutput);
    }
}
