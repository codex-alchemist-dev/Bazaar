using System.Runtime.InteropServices;
using Cdax.Kodo.Sentinel;

namespace Bazaar.Kodo.Sentinel.Tests;

public sealed class ProcessKodoLauncherTests : IDisposable
{
    private static readonly bool _windows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private ProcessKodoLauncher Launcher(string body)
    {
        Directory.CreateDirectory(_dir.Combine("rt", "slot-a"));
        string entry = _windows ? "kodo.cmd" : "kodo";
        string path = _dir.Combine("rt", "slot-a", entry);
        File.WriteAllText(path, _windows ? "@echo off\r\n" + body : "#!/bin/sh\n" + body + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return new ProcessKodoLauncher(
            new SentinelOptions { RuntimeRoot = _dir.Combine("rt"), DataRoot = _dir.Combine("data"), TrustedKeysFile = "k", KodoEntryPoint = entry },
            TimeProvider.System);
    }

    [Fact]
    public async Task A_process_that_exits_reports_its_exit_code()
    {
        ProcessKodoLauncher launcher = Launcher(_windows ? "exit /b 3" : "exit 3");

        KodoRunResult run = await launcher.RunUntilExitAsync("slot-a", TestContext.Current.CancellationToken);

        Assert.True(run.Started);
        Assert.Equal(3, run.ExitCode);
    }

    [Fact]
    public async Task The_child_gets_the_slot_and_data_directory_in_its_environment()
    {
        string marker = _dir.Combine("env.txt");
        ProcessKodoLauncher launcher = Launcher(_windows
            ? $"echo %{ProcessKodoLauncher.SlotVariable}%>\"{marker}\""
            : $"echo \"${ProcessKodoLauncher.SlotVariable}\" > \"{marker}\"");

        await launcher.RunUntilExitAsync("slot-a", TestContext.Current.CancellationToken);

        Assert.Equal("slot-a", File.ReadAllText(marker).Trim());
    }

    [Fact]
    public async Task A_missing_entry_point_is_a_failed_start_not_an_exception()
    {
        var launcher = new ProcessKodoLauncher(
            new SentinelOptions { RuntimeRoot = _dir.Combine("rt"), DataRoot = _dir.Combine("data"), TrustedKeysFile = "k" },
            TimeProvider.System);

        Assert.False((await launcher.RunUntilExitAsync("slot-a", TestContext.Current.CancellationToken)).Started);
        Assert.Equal(KodoRunKind.FailedToStart, (await launcher.RunProbationAsync("slot-a", TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken)).Kind);
    }

    [Fact]
    public async Task An_entry_point_that_climbs_out_of_the_slot_is_a_failed_start()
    {
        Launcher("exit 0");
        File.WriteAllText(_dir.Combine("rt", "outside"), "x");
        var launcher = new ProcessKodoLauncher(
            new SentinelOptions { RuntimeRoot = _dir.Combine("rt"), DataRoot = _dir.Combine("data"), TrustedKeysFile = "k", KodoEntryPoint = "../outside" },
            TimeProvider.System);

        Assert.False((await launcher.RunUntilExitAsync("slot-a", TestContext.Current.CancellationToken)).Started);
    }

    [Fact]
    public async Task Probation_reports_an_early_exit()
    {
        ProcessKodoLauncher launcher = Launcher(_windows ? "exit /b 7" : "exit 7");

        KodoRunOutcome outcome = await launcher.RunProbationAsync("slot-a", TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(KodoRunKind.Exited, outcome.Kind);
        Assert.Equal(7, outcome.ExitCode);
    }

    [Fact]
    public async Task Probation_stops_a_process_that_survives_the_window()
    {
        ProcessKodoLauncher launcher = Launcher(_windows ? "ping -n 30 127.0.0.1 >nul" : "sleep 30");

        KodoRunOutcome outcome = await launcher.RunProbationAsync("slot-a", TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);

        Assert.Equal(KodoRunKind.SurvivedWindow, outcome.Kind);
    }

    [Fact]
    public async Task Cancelling_a_supervised_run_stops_the_process_and_rethrows()
    {
        ProcessKodoLauncher launcher = Launcher(_windows ? "ping -n 30 127.0.0.1 >nul" : "sleep 30");
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await launcher.RunUntilExitAsync("slot-a", cts.Token));
    }

    private ProcessKodoLauncher TwoSlots(string oldBody, string candidateBody, int timeoutSeconds = 30, bool handoff = true)
    {
        foreach ((string slot, string body) in new[] { ("slot-a", oldBody), ("slot-b", candidateBody) })
        {
            Directory.CreateDirectory(_dir.Combine("rt", slot));
            string path = _dir.Combine("rt", slot, "kodo");
            File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        return new ProcessKodoLauncher(
            new SentinelOptions
            {
                RuntimeRoot = _dir.Combine("rt"),
                DataRoot = _dir.Combine("data"),
                TrustedKeysFile = "k",
                KodoEntryPoint = "kodo",
                HandoffEnabled = handoff,
                HandoffTimeoutSeconds = timeoutSeconds,
            },
            TimeProvider.System);
    }

    private string Request => _dir.Combine("data", ProcessKodoLauncher.HandoffFolderName, ProcessKodoLauncher.HandoffRequestFileName);

    [Fact]
    public async Task A_switch_asks_the_old_slot_to_stop_and_holds_the_run_loop_until_it_ends()
    {
        Assert.SkipWhen(_windows, "The handoff scripts use sh.");
        string marker = _dir.Combine("candidate.txt");
        ProcessKodoLauncher launcher = TwoSlots(
            $"while [ ! -f \"${ProcessKodoLauncher.HandoffDirectoryVariable}/{ProcessKodoLauncher.HandoffRequestFileName}\" ]; do sleep 0.1; done; exit 0",
            $"echo \"${ProcessKodoLauncher.HandoffWaitVariable}\" > \"{marker}\"; sleep 30");
        Task<KodoRunResult> loop = launcher.RunUntilExitAsync("slot-a", TestContext.Current.CancellationToken);
        await Task.Delay(300, TestContext.Current.CancellationToken);

        KodoRunOutcome outcome = await launcher.RunProbationAsync("slot-b", TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);

        Assert.Equal(KodoRunKind.SurvivedWindow, outcome.Kind);
        Assert.Equal("30", File.ReadAllText(marker).Trim());
        Assert.Contains("\"slot\":\"slot-a\"", File.ReadAllText(Request), StringComparison.Ordinal);
        Assert.False(loop.IsCompleted, "the run loop must not start the next child before the switch ends");

        launcher.CompleteHandoff();

        KodoRunResult run = await loop.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(0, run.ExitCode);
        Assert.False(File.Exists(Request));
    }

    [Fact]
    public async Task An_old_slot_that_does_not_let_go_in_time_fails_the_probation_and_is_left_running()
    {
        Assert.SkipWhen(_windows, "The handoff scripts use sh.");
        ProcessKodoLauncher launcher = TwoSlots("sleep 30", "sleep 30", timeoutSeconds: 1);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task<KodoRunResult> loop = launcher.RunUntilExitAsync("slot-a", cts.Token);
        await Task.Delay(300, TestContext.Current.CancellationToken);

        KodoRunOutcome outcome = await launcher.RunProbationAsync("slot-b", TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(KodoRunKind.FailedToStart, outcome.Kind);
        Assert.False(File.Exists(Request));
        Assert.False(loop.IsCompleted);
        launcher.CompleteHandoff();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop);
    }

    [Fact]
    public async Task A_candidate_that_exits_while_the_old_slot_still_runs_is_reported_as_exited()
    {
        Assert.SkipWhen(_windows, "The handoff scripts use sh.");
        ProcessKodoLauncher launcher = TwoSlots("sleep 30", "exit 1");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task<KodoRunResult> loop = launcher.RunUntilExitAsync("slot-a", cts.Token);
        await Task.Delay(300, TestContext.Current.CancellationToken);

        KodoRunOutcome outcome = await launcher.RunProbationAsync("slot-b", TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(KodoRunKind.Exited, outcome.Kind);
        Assert.Equal(1, outcome.ExitCode);
        launcher.CompleteHandoff();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop);
    }

    [Fact]
    public async Task With_the_handoff_off_no_request_is_written_and_the_candidate_gets_no_wait()
    {
        Assert.SkipWhen(_windows, "The handoff scripts use sh.");
        string marker = _dir.Combine("candidate.txt");
        ProcessKodoLauncher launcher = TwoSlots("sleep 30", $"echo \"wait=${ProcessKodoLauncher.HandoffWaitVariable}\" > \"{marker}\"; sleep 30", handoff: false);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task<KodoRunResult> loop = launcher.RunUntilExitAsync("slot-a", cts.Token);
        await Task.Delay(300, TestContext.Current.CancellationToken);

        KodoRunOutcome outcome = await launcher.RunProbationAsync("slot-b", TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);

        Assert.Equal(KodoRunKind.SurvivedWindow, outcome.Kind);
        Assert.Equal("wait=", File.ReadAllText(marker).Trim());
        Assert.False(File.Exists(Request));
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop);
    }

    [Fact]
    public void The_handoff_timeout_must_be_from_5_to_300_seconds()
    {
        Assert.Null(new SentinelOptions { RuntimeRoot = "a", DataRoot = "b", TrustedKeysFile = "k", HandoffTimeoutSeconds = 5 }.Validate());
        Assert.NotNull(new SentinelOptions { RuntimeRoot = "a", DataRoot = "b", TrustedKeysFile = "k", HandoffTimeoutSeconds = 4 }.Validate());
        Assert.NotNull(new SentinelOptions { RuntimeRoot = "a", DataRoot = "b", TrustedKeysFile = "k", HandoffTimeoutSeconds = 301 }.Validate());
    }
}
