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

/// <summary>Ends a slot-switch lock handoff (doc 46 section 6.3, PROPOSED option B) so the run loop may start the next child.</summary>
public interface IKodoHandoff
{
    /// <summary>Ends a handoff that is in progress; does nothing when there is none. Safe to call more than once.</summary>
    void CompleteHandoff();
}

/// <summary>
/// Starts Kodo as a child process from a slot (doc 46 sections 5.2 and 6.3). The sentinel is the only component that does this. The child
/// gets the slot id and the data directory in its environment, runs with the slot as its working directory, and is stopped with its
/// whole process tree when the sentinel stops or a probation window ends. No shell is involved and no argument is built from data.
/// </summary>
public sealed class ProcessKodoLauncher(SentinelOptions options, TimeProvider time) : IKodoProcessLauncher, IKodoRunner, IKodoStopper, IKodoHandoff
{
    private readonly Lock _currentGate = new();
    private Process? _current;
    private string? _currentSlot;
    private TaskCompletionSource? _handoff;

    /// <summary>The environment variable that names the slot Kodo was started from.</summary>
    public const string SlotVariable = "KODO_SLOT";

    /// <summary>The environment variable that names Kodo's data directory.</summary>
    public const string DataVariable = "KODO_DATA_DIR";

    /// <summary>The environment variable that names the folder for handoff requests (see <c>InstanceLockHandoff</c> in the server host).</summary>
    public const string HandoffDirectoryVariable = "KODO_HANDOFF_DIR";

    /// <summary>The environment variable that makes a candidate wait this many seconds for the instance lock instead of refusing at once.</summary>
    public const string HandoffWaitVariable = "KODO_HANDOFF_WAIT_SECONDS";

    /// <summary>The handoff folder inside the data root.</summary>
    public const string HandoffFolderName = "kodo.sentinel.handoff";

    /// <summary>The request file the old slot watches.</summary>
    public const string HandoffRequestFileName = "request.json";

    private string HandoffDirectory => Path.Combine(Path.GetFullPath(options.DataRoot), HandoffFolderName);

    /// <inheritdoc />
    public async Task<KodoRunOutcome> RunProbationAsync(string slotId, TimeSpan window, CancellationToken cancellationToken)
    {
        // Lock handoff (doc 46 6.3, PROPOSED option B): the old slot still serves and holds the database instance lock. The candidate starts
        // and waits for the lock; the old slot is asked to stop gracefully and releases the lock only when it has exited. The run loop is
        // held back (see RunUntilExitAsync) until the handoff is completed, so it cannot start the candidate a second time.
        Process? old = null;
        string? oldSlot = null;
        lock (_currentGate)
        {
            if (options.HandoffEnabled && _current is { } running && _currentSlot is { } runningSlot && !running.HasExited)
            {
                old = running;
                oldSlot = runningSlot;
                _handoff ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        using Process? process = TryStart(slotId, old is null ? null : options.HandoffTimeoutSeconds);
        if (process is null)
        {
            CompleteHandoff();
            return new KodoRunOutcome(KodoRunKind.FailedToStart, null);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task exited = process.WaitForExitAsync(CancellationToken.None);
        if (old is not null)
        {
            WriteHandoffRequest(oldSlot!);
            Task oldExited = old.WaitForExitAsync(CancellationToken.None);
            Task handoffTimeout = Task.Delay(TimeSpan.FromSeconds(options.HandoffTimeoutSeconds), time, timeout.Token);
            Task step = await Task.WhenAny(oldExited, exited, handoffTimeout).ConfigureAwait(false);
            if (step == handoffTimeout)
            {
                // The old slot did not let go in time. It keeps its lock and keeps serving what it can; the candidate is not given a window.
                Stop(process);
                DeleteHandoffRequest();
                return new KodoRunOutcome(KodoRunKind.FailedToStart, null);
            }

            await timeout.CancelAsync().ConfigureAwait(false);
            if (step == exited)
            {
                DeleteHandoffRequest();
                return new KodoRunOutcome(KodoRunKind.Exited, process.ExitCode);
            }
        }

        using var windowTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task windowEnded = Task.Delay(window, time, windowTimeout.Token);
        Task first = await Task.WhenAny(exited, windowEnded).ConfigureAwait(false);
        if (first == exited)
        {
            await windowTimeout.CancelAsync().ConfigureAwait(false);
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
            _currentSlot = slotId;
        }

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            TaskCompletionSource? handoff;
            lock (_currentGate)
            {
                handoff = _handoff;
            }

            if (handoff is not null)
            {
                // This child stopped because the next slot asked it to. The loop must not start a child until the switch has ended.
                await handoff.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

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
                if (ReferenceEquals(_current, process))
                {
                    _current = null;
                    _currentSlot = null;
                }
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

            // A switch that handed the lock over has already stopped this child; ending the handoff lets the run loop start the new slot.
            Stop(process);
            CompleteHandoffLocked();
            return true;
        }
    }

    /// <inheritdoc />
    public void CompleteHandoff()
    {
        lock (_currentGate)
        {
            CompleteHandoffLocked();
        }
    }

    private void CompleteHandoffLocked()
    {
        if (_handoff is { } handoff)
        {
            _handoff = null;
            DeleteHandoffRequest();
            handoff.TrySetResult();
        }
    }

    private void WriteHandoffRequest(string oldSlot)
    {
        try
        {
            Directory.CreateDirectory(HandoffDirectory);
            string path = Path.Combine(HandoffDirectory, HandoffRequestFileName);
            string temp = path + ".tmp";
            using (var stream = File.Create(temp))
            using (var writer = new System.Text.Json.Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("slot", oldSlot);
                writer.WriteEndObject();
            }

            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Without the request the old slot never stops, so the timeout ends the switch and it rolls back.
        }
    }

    private void DeleteHandoffRequest()
    {
        try
        {
            File.Delete(Path.Combine(HandoffDirectory, HandoffRequestFileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover request is ignored by a process that started after it was written.
        }
    }

    private Process? TryStart(string slotId, int? handoffWaitSeconds = null)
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
        if (options.HandoffEnabled)
        {
            info.Environment[HandoffDirectoryVariable] = HandoffDirectory;
        }

        if (handoffWaitSeconds is { } wait)
        {
            info.Environment[HandoffWaitVariable] = wait.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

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
