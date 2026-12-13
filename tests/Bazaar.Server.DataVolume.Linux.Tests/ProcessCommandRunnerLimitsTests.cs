using System.Diagnostics;
using Bazaar.Server.DataVolume.Linux;
using Bazaar.Server.Processes;

namespace Bazaar.Server.DataVolume.Linux.Tests;

/// <summary>The production command runner against a real shell: the time limit, the tree kill and the output cap (docs/design/16).</summary>
public sealed class ProcessCommandRunnerLimitsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_command_past_its_time_limit_is_killed_with_its_child_and_reported_as_timed_out()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "These tests drive /bin/sh.");
        var pidFile = Path.Combine(Path.GetTempPath(), "bazaar-dv-" + Guid.NewGuid().ToString("N") + ".pid");
        try
        {
            var runner = new ProcessCommandRunner(new BoundedProcessOptions(TimeSpan.FromSeconds(1), 4096));
            var watch = System.Diagnostics.Stopwatch.StartNew();

            var error = await Assert.ThrowsAsync<CommandLimitExceededException>(() => runner.RunAsync(
                "/bin/sh",
                ["-c", $"sleep 60 & echo $! > '{pidFile}'; wait"],
                ReadOnlyMemory<byte>.Empty,
                Ct).AsTask());

            Assert.True(error.TimedOut);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), "The limit must fire near its time, not wait for the child.");
            var childPid = int.Parse(File.ReadAllText(pidFile).Trim(), System.Globalization.CultureInfo.InvariantCulture);
            await AssertGoneAsync(childPid);
        }
        finally
        {
            File.Delete(pidFile);
        }
    }

    [Fact]
    public async Task A_command_that_writes_past_the_output_cap_is_killed_and_reported_as_output_exceeded()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "These tests drive /bin/sh.");
        var runner = new ProcessCommandRunner(new BoundedProcessOptions(TimeSpan.FromMinutes(1), 1000));

        var error = await Assert.ThrowsAsync<CommandLimitExceededException>(() => runner.RunAsync(
            "/bin/sh",
            ["-c", "head -c 200000 /dev/zero | tr '\0' a; sleep 60"],
            ReadOnlyMemory<byte>.Empty,
            Ct).AsTask());

        Assert.False(error.TimedOut);
    }

    [Fact]
    public async Task A_quick_command_returns_its_exit_code_and_receives_its_key_bytes_on_stdin()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "These tests drive /bin/sh.");
        var runner = new ProcessCommandRunner(new BoundedProcessOptions(TimeSpan.FromMinutes(1), 4096));

        var result = await runner.RunAsync("/bin/sh", ["-c", "cat; exit 4"], "key-bytes"u8.ToArray(), Ct);

        Assert.Equal(4, result.ExitCode);
        Assert.Equal("key-bytes", result.StandardOutput);
    }

    /// <summary>The child is gone or already a zombie: the tree kill reached it. Polls briefly because the kill is asynchronous.</summary>
    private static async Task AssertGoneAsync(int pid)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            var stat = Path.Combine("/proc", pid.ToString(System.Globalization.CultureInfo.InvariantCulture), "stat");
            if (!File.Exists(stat))
                return;

            var state = File.ReadAllText(stat).Split(' ', 4) is { Length: >= 3 } fields ? fields[2] : "?";
            if (state == "Z")
                return;

            await Task.Delay(100, Ct);
        }

        Assert.Fail($"The child process {pid} survived the tree kill.");
    }
}
