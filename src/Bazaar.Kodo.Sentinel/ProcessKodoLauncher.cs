using System.Diagnostics;
using Cdax.Kodo.Sentinel;

namespace Bazaar.Kodo.Sentinel;

/// <summary>How a supervised Kodo run ended.</summary>
/// <param name="Started">False when the process could not be started from the slot.</param>
/// <param name="ExitCode">The exit code, or null when the run was stopped by the sentinel or never started.</param>
public sealed record KodoRunResult(bool Started, int? ExitCode);

/// <summary>Runs Kodo from a slot until it exits. The worker restarts it with backoff (doc 46 section 7.1).</summary>
public interface IKodoRunner
{
    /// <summary>Starts Kodo from <paramref name="slotId"/> and returns when it exits, or when <paramref name="cancellationToken"/> stops it.</summary>
    Task<KodoRunResult> RunUntilExitAsync(string slotId, CancellationToken cancellationToken);
}

/// <summary>Stops the running Kodo child so the run loop starts it again (an operator restart or a slot switch).</summary>
public interface IKodoStopper
{
    /// <summary>Stops the current child with its process tree. False when none is running.</summary>
    bool StopCurrent();
}

/// <summary>
/// Starts Kodo as a child process from a slot (doc 46 sections 5.2 and 6.3). The sentinel is the only component that does this. The child
/// gets the slot id and the data directory in its environment, runs with the slot as its working directory, and is stopped with its
/// whole process tree when the sentinel stops or a probation window ends. No shell is involved and no argument is built from data.
/// </summary>
public sealed class ProcessKodoLauncher(SentinelOptions options, TimeProvider time) : IKodoProcessLauncher, IKodoRunner, IKodoStopper
{
    private readonly Lock _currentGate = new();
    private Process? _current;

    /// <summary>The environment variable that names the slot Kodo was started from.</summary>
    public const string SlotVariable = "KODO_SLOT";

    /// <summary>The environment variable that names Kodo's data directory.</summary>
    public const string DataVariable = "KODO_DATA_DIR";

    /// <inheritdoc />
    public async Task<KodoRunOutcome> RunProbationAsync(string slotId, TimeSpan window, CancellationToken cancellationToken)
    {
        using Process? process = TryStart(slotId);
        if (process is null)
        {
            return new KodoRunOutcome(KodoRunKind.FailedToStart, null);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task exited = process.WaitForExitAsync(CancellationToken.None);
        Task windowEnded = Task.Delay(window, time, timeout.Token);
        Task first = await Task.WhenAny(exited, windowEnded).ConfigureAwait(false);
        if (first == exited)
        {
            await timeout.CancelAsync().ConfigureAwait(false);
            return new KodoRunOutcome(KodoRunKind.Exited, process.ExitCode);
        }

        Stop(process);
        cancellationToken.ThrowIfCancellationRequested();
        return new KodoRunOutcome(KodoRunKind.SurvivedWindow, null);
    }

    /// <inheritdoc />
    public async Task<KodoRunResult> RunUntilExitAsync(string slotId, CancellationToken cancellationToken)
    {
        using Process? process = TryStart(slotId);
        if (process is null)
        {
            return new KodoRunResult(false, null);
        }

        lock (_currentGate)
        {
            _current = process;
        }

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return new KodoRunResult(true, process.ExitCode);
        }
        catch (OperationCanceledException)
        {
            Stop(process);
            throw;
        }
        finally
        {
            lock (_currentGate)
            {
                _current = null;
            }
        }
    }

    /// <inheritdoc />
    public bool StopCurrent()
    {
        lock (_currentGate)
        {
            if (_current is not { } process)
            {
                return false;
            }

            Stop(process);
            return true;
        }
    }

    private Process? TryStart(string slotId)
    {
        string slot = Path.Combine(Path.GetFullPath(options.RuntimeRoot), slotId);
        string entry = Path.GetFullPath(Path.Combine(slot, options.KodoEntryPoint));
        if (!entry.StartsWith(slot + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(entry))
        {
            return null;
        }

        var info = new ProcessStartInfo(entry)
        {
            WorkingDirectory = slot,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        info.Environment[SlotVariable] = slotId;
        info.Environment[DataVariable] = Path.GetFullPath(options.DataRoot);
        try
        {
            return Process.Start(info);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(TimeSpan.FromSeconds(10));
            }
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
    }
}
