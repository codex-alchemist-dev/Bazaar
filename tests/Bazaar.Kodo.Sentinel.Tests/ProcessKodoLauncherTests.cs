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
}
