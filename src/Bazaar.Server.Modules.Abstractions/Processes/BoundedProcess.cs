using System.Diagnostics;
using System.Text;

namespace Bazaar.Server.Processes;

/// <summary>
/// The limits of one child process run (weekly audit 2026-12-07, W5). A run that passes <see cref="Timeout"/> is killed with its children; a
/// run that writes more than <see cref="MaxOutputChars"/> characters to one stream is killed too, because a caller that parses the output
/// must never see it silently cut.
/// </summary>
/// <param name="Timeout">Wall-clock limit of the run. Must be positive.</param>
/// <param name="MaxOutputChars">Most characters kept from each of stdout and stderr. Must be positive.</param>
/// <param name="KillGrace">How long to wait for the process and its pipes to close after the kill. Null: five seconds.</param>
public sealed record BoundedProcessOptions(TimeSpan Timeout, int MaxOutputChars, TimeSpan? KillGrace = null)
{
    /// <summary>Throws when a limit is not positive, so a bad setting fails at composition and never becomes "no limit".</summary>
    public BoundedProcessOptions Validated() =>
        Timeout > TimeSpan.Zero && MaxOutputChars >= 1 && (KillGrace is null || KillGrace > TimeSpan.Zero)
            ? this
            : throw new ArgumentOutOfRangeException(nameof(Timeout), "A process limit needs a positive timeout, output cap and kill grace.");

    /// <summary>
    /// Reads operator settings over <paramref name="fallback"/>: <paramref name="timeout"/> is a time span with colons (<c>00:15:00</c>) or whole seconds
    /// (<c>900</c>), <paramref name="maxOutputChars"/> a whole number. A missing, unreadable or non-positive value keeps the fallback, so a bad setting is never "no limit".
    /// </summary>
    public static BoundedProcessOptions FromSettings(string? timeout, string? maxOutputChars, BoundedProcessOptions fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        var limit = fallback.Timeout;
        if (!string.IsNullOrWhiteSpace(timeout))
        {
            var parsed = timeout.Contains(':', StringComparison.Ordinal)
                ? TimeSpan.TryParse(timeout, System.Globalization.CultureInfo.InvariantCulture, out var span) ? span : TimeSpan.Zero
                : double.TryParse(timeout, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds is >= 0 and < 31_536_000 ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;
            if (parsed >= TimeSpan.FromSeconds(1))
            {
                limit = parsed;
            }
        }

        var cap = int.TryParse(maxOutputChars, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var chars) && chars >= 1 ? chars : fallback.MaxOutputChars;
        return fallback with { Timeout = limit, MaxOutputChars = cap };
    }
}

/// <summary>What one bounded run produced.</summary>
/// <param name="ExitCode">The exit code, or -1 when the run was killed for time or output.</param>
/// <param name="StandardOutput">Captured stdout (at most the output cap).</param>
/// <param name="StandardError">Captured stderr (at most the output cap).</param>
/// <param name="TimedOut">The run passed its time limit and its process tree was killed.</param>
/// <param name="OutputExceeded">A stream passed the output cap and the process tree was killed. The captured text is a prefix and must not be parsed.</param>
public sealed record BoundedProcessResult(int ExitCode, string StandardOutput, string StandardError, bool TimedOut = false, bool OutputExceeded = false)
{
    /// <summary>The run ended by itself with exit code 0.</summary>
    public bool Succeeded => ExitCode == 0 && !TimedOut && !OutputExceeded;
}

/// <summary>
/// The one place a child process is waited on with a time limit, a kill of the whole process tree and a bounded capture (W5). Runners start
/// the <see cref="Process"/> themselves (so they keep their own start-failure error type and allow-lists) and hand it here.
/// </summary>
public static class BoundedProcess
{
    private static readonly TimeSpan _defaultKillGrace = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Waits for <paramref name="process"/> within <paramref name="options"/>. The process must have been started with redirected stdout and
    /// stderr (and stdin when <paramref name="standardInput"/> is given). The process is not disposed. Cancelling <paramref name="ct"/> kills
    /// the tree and throws; a timeout or an over-long output kills the tree and is reported in the result.
    /// </summary>
    public static Task<BoundedProcessResult> RunAsync(Process process, BoundedProcessOptions options, CancellationToken ct, string? standardInput = null) =>
        RunCoreAsync(
            process,
            options,
            standardInput is null
                ? null
                : async (p, token) =>
                {
                    await p.StandardInput.WriteAsync(standardInput.AsMemory(), token).ConfigureAwait(false);
                    p.StandardInput.Close();
                },
            ct);

    /// <summary>
    /// The same bounded wait with raw bytes on stdin, for a binary secret that must not pass through a string. A program that exits without
    /// reading its input is not an error here: its exit code says why. The process must have been started with redirected stdin.
    /// </summary>
    public static Task<BoundedProcessResult> RunAsync(Process process, BoundedProcessOptions options, ReadOnlyMemory<byte> standardInput, CancellationToken ct) =>
        RunCoreAsync(
            process,
            options,
            async (p, token) =>
            {
                try
                {
                    await p.StandardInput.BaseStream.WriteAsync(standardInput, token).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    // The program closed its input early; its exit code is the answer.
                }

                p.StandardInput.Close();
            },
            ct);

    private static async Task<BoundedProcessResult> RunCoreAsync(Process process, BoundedProcessOptions options, Func<Process, CancellationToken, Task>? writeInput, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(options);
        options.Validated();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(options.Timeout);
        var exceeded = 0;
        var stdout = new CappedText(options.MaxOutputChars);
        var stderr = new CappedText(options.MaxOutputChars);
        void OnExceeded()
        {
            if (Interlocked.Exchange(ref exceeded, 1) == 0)
            {
                KillTree(process);
            }
        }

        var pumps = Task.WhenAll(stdout.PumpAsync(process.StandardOutput, OnExceeded), stderr.PumpAsync(process.StandardError, OnExceeded));
        try
        {
            if (writeInput is not null)
            {
                await writeInput(process, limit.Token).ConfigureAwait(false);
            }

            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            await pumps.WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException && (limit.IsCancellationRequested || Volatile.Read(ref exceeded) == 1))
        {
            // Cancelled, past the limit, or the pipe broke because the tree was killed: no child may outlive this call.
            await KillAndDrainAsync(process, pumps, options.KillGrace ?? _defaultKillGrace).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            return new BoundedProcessResult(-1, stdout.ToString(), stderr.ToString(), TimedOut: Volatile.Read(ref exceeded) == 0, OutputExceeded: Volatile.Read(ref exceeded) == 1);
        }
        catch
        {
            await KillAndDrainAsync(process, pumps, options.KillGrace ?? _defaultKillGrace).ConfigureAwait(false);
            throw;
        }

        if (Volatile.Read(ref exceeded) == 1)
        {
            return new BoundedProcessResult(-1, stdout.ToString(), stderr.ToString(), OutputExceeded: true);
        }

        return new BoundedProcessResult(process.ExitCode, stdout.ToString(), stderr.ToString());
    }

    private static async Task KillAndDrainAsync(Process process, Task pumps, TimeSpan grace)
    {
        KillTree(process);
        try
        {
            await process.WaitForExitAsync().WaitAsync(grace).ConfigureAwait(false);
            await pumps.WaitAsync(grace).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException or ObjectDisposedException)
        {
            // A pipe held by something outside the tree: give up on the text, the process is gone.
        }
    }

    private static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Exited between the check and the kill.
        }
    }

    /// <summary>Reads a stream to its end, keeping at most a fixed number of characters; reaching the cap calls <c>onExceeded</c> and the rest is drained.</summary>
    private sealed class CappedText(int cap)
    {
        private readonly StringBuilder _text = new();
        private readonly Lock _gate = new();

        public async Task PumpAsync(StreamReader reader, Action onExceeded)
        {
            var buffer = new char[4096];
            try
            {
                int n;
                var over = false;
                while ((n = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
                {
                    lock (_gate)
                    {
                        var room = cap - _text.Length;
                        if (room > 0)
                        {
                            _text.Append(buffer, 0, Math.Min(n, room));
                        }

                        over = n > room;
                    }

                    if (over)
                    {
                        onExceeded();
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // The pipe closed under the read (the process was killed).
            }
        }

        public override string ToString()
        {
            lock (_gate)
            {
                return _text.ToString();
            }
        }
    }
}
