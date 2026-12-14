using Bazaar.Server.CompanyBuild;
using Bazaar.Server.Processes;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.CompanyBuild.Tests;

/// <summary>The company build's child processes are bounded (weekly audit 2026-12-14, W7): a hung tool is killed at its limit with its children, a flood is cut, and a failure is typed.</summary>
public sealed class CompanyBuildProcessRunnerTests
{
    private static readonly BoundedProcessOptions _short = new(TimeSpan.FromSeconds(2), 4096);

    private static bool IsAlive(int pid)
    {
        // Killed and reaped processes disappear; a zombie is dead, so it counts as not alive.
        var stat = Path.Combine("/proc", pid.ToString(System.Globalization.CultureInfo.InvariantCulture), "stat");
        return File.Exists(stat) && !File.ReadAllText(stat).Contains(") Z ", StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_hung_build_tool_is_killed_at_its_limit_together_with_its_children()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tool is a shell script.");
        var pidFile = Path.Combine(Path.GetTempPath(), "cb-child-" + Guid.NewGuid().ToString("N"));
        try
        {
            // The shell starts a sleeping child and writes its pid, then waits; only a tree kill ends the child.
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var error = await Assert.ThrowsAsync<CompanyBuildProcessException>(() => ProcessRunner.RunAsync(
                "sh",
                ["-c", $"sleep 60 & echo $! > '{pidFile}'; wait"],
                workingDirectory: null,
                _short,
                TestContext.Current.CancellationToken));

            Assert.True(error.TimedOut);
            Assert.False(error.OutputExceeded);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));
            var pid = int.Parse(File.ReadAllText(pidFile).Trim(), System.Globalization.CultureInfo.InvariantCulture);
            Assert.False(IsAlive(pid));
        }
        finally
        {
            File.Delete(pidFile);
        }
    }

    [Fact]
    public async Task A_build_tool_that_floods_output_is_killed_and_reported_as_over_the_cap()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tool is a shell command.");
        var error = await Assert.ThrowsAsync<CompanyBuildProcessException>(() => ProcessRunner.RunAsync(
            "sh",
            ["-c", "yes flood-flood-flood-flood"],
            workingDirectory: null,
            new BoundedProcessOptions(TimeSpan.FromSeconds(60), 4096),
            TestContext.Current.CancellationToken));

        Assert.True(error.OutputExceeded);
        Assert.False(error.TimedOut);
    }

    [Fact]
    public async Task A_non_zero_exit_throws_the_typed_failure_with_the_stderr_tail()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tool is a shell command.");
        var error = await Assert.ThrowsAsync<CompanyBuildProcessException>(() => ProcessRunner.RunAsync(
            "sh",
            ["-c", "echo broken-build 1>&2; exit 3"],
            workingDirectory: null,
            _short,
            TestContext.Current.CancellationToken));

        Assert.False(error.TimedOut);
        Assert.False(error.OutputExceeded);
        Assert.Contains("exited with code 3", error.Message, StringComparison.Ordinal);
        Assert.Contains("broken-build", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_clean_run_returns_and_a_cancelled_run_throws_cancellation()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake tool is a shell command.");
        await ProcessRunner.RunAsync("sh", ["-c", "exit 0"], workingDirectory: null, _short, TestContext.Current.CancellationToken);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProcessRunner.RunAsync("sh", ["-c", "sleep 60"], workingDirectory: null, new BoundedProcessOptions(TimeSpan.FromMinutes(5), 4096), cts.Token));
    }

    [Fact]
    public void The_operator_limits_are_read_from_settings_and_a_bad_value_keeps_the_default()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:CompanyBuild:Build:Timeout"] = "00:45:00",
            ["Bazaar:CompanyBuild:Package:Timeout"] = "not-a-time",
        }).Build();

        var limits = CompanyBuildProcessLimits.FromConfiguration(config);

        Assert.Equal(TimeSpan.FromMinutes(45), limits.Build.Timeout);
        Assert.Equal(CompanyBuildProcessLimits.Defaults.Package.Timeout, limits.Package.Timeout);
        Assert.Equal(CompanyBuildProcessLimits.DefaultMaxOutputChars, limits.Build.MaxOutputChars);
        Assert.Equal(CompanyBuildProcessLimits.Defaults.Build.Timeout, CompanyBuildProcessLimits.FromConfiguration(new ConfigurationBuilder().Build()).Build.Timeout);
    }
}
