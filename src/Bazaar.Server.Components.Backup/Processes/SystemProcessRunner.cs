using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Components.Backup.Processes;

/// <summary>
/// Limits for one external process run (doc 33, backups; doc 01 bounded work). Defaults are generous for a real base backup and
/// still finite: a hung tool is killed instead of holding a pass forever.
/// </summary>
public sealed class ProcessRunnerOptions
{
    /// <summary><c>backup.process_timeout_s</c>: wall-clock limit for one tool run. The whole process tree is killed at the limit.</summary>
    public int TimeoutSeconds { get; set; } = 6 * 60 * 60;

    /// <summary><c>backup.process_output_max_kib</c>: bytes kept per output stream. The tool keeps running; the rest is dropped.</summary>
    public int OutputMaxKib { get; set; } = 1024;

    /// <summary>How long to wait for the pipes to close after the kill, in seconds.</summary>
    public int KillGraceSeconds { get; set; } = 5;
}

/// <summary>Registers the process runner with its bounds read from <c>Bazaar:Backup:Process</c>.</summary>
public static class ProcessRunnerServiceCollectionExtensions
{
    /// <summary>Configuration section of <see cref="ProcessRunnerOptions"/>.</summary>
    public const string SectionName = "Bazaar:Backup:Process";

    /// <summary>Adds <see cref="IProcessRunner"/> (<see cref="SystemProcessRunner"/>) and its options unless already registered.</summary>
    public static IServiceCollection AddBackupProcessRunner(this IServiceCollection services, IConfiguration configuration)
    {
        var options = new ProcessRunnerOptions();
        configuration.GetSection(SectionName).Bind(options);
        if (options.TimeoutSeconds < 1 || options.OutputMaxKib < 1 || options.KillGraceSeconds < 1)
            throw new InvalidOperationException($"{SectionName}: TimeoutSeconds, OutputMaxKib and KillGraceSeconds must be at least one.");

        services.TryAddSingleton(options);
        services.TryAddSingleton<IProcessRunner, SystemProcessRunner>();
        return services;
    }
}

/// <summary>Runs tools through <see cref="Process"/> with <see cref="ProcessStartInfo.ArgumentList"/>; no shell is involved.</summary>
public sealed class SystemProcessRunner(ProcessRunnerOptions? options = null) : IProcessRunner
{
    /// <summary>Appended to a stream that hit the output cap.</summary>
    public const string TruncationMarker = "\n[output truncated]";

    private readonly ProcessRunnerOptions _options = options ?? new ProcessRunnerOptions();

    public async Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment,
        CancellationToken ct)
    {
        var info = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in arguments)
            info.ArgumentList.Add(a);
        if (environment is not null)
            foreach (var (k, v) in environment)
                info.Environment[k] = v;

        var cap = Math.Max(1, _options.OutputMaxKib) * 1024L;
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {fileName}.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.TimeoutSeconds)));

        var stdout = new CappedText(cap);
        var stderr = new CappedText(cap);
        var pumps = Task.WhenAll(stdout.PumpAsync(process.StandardOutput), stderr.PumpAsync(process.StandardError));
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            await pumps.WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The caller cancelled or the time limit passed: either way no child may outlive this call.
            await KillTreeAsync(process, pumps).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
                throw;
            return new ProcessResult(-1, stdout.ToString(), stderr.ToString())
            {
                TimedOut = true,
                OutputTruncated = stdout.Truncated || stderr.Truncated,
            };
        }

        return new ProcessResult(process.ExitCode, stdout.ToString(), stderr.ToString())
        {
            OutputTruncated = stdout.Truncated || stderr.Truncated,
        };
    }

    private async Task KillTreeAsync(Process process, Task pumps)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Exited between the check and the kill.
        }

        var grace = TimeSpan.FromSeconds(Math.Max(1, _options.KillGraceSeconds));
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

    /// <summary>Reads a stream to its end, keeping at most a fixed number of characters and draining the rest.</summary>
    private sealed class CappedText(long cap)
    {
        private readonly StringBuilder _text = new();
        private readonly Lock _gate = new();
        private long _kept;

        public bool Truncated { get; private set; }

        public async Task PumpAsync(StreamReader reader)
        {
            var buffer = new char[4096];
            try
            {
                int n;
                while ((n = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
                {
                    lock (_gate)
                    {
                        var room = cap - _kept;
                        if (room > 0)
                        {
                            var take = (int)Math.Min(room, n);
                            _text.Append(buffer, 0, take);
                            _kept += take;
                        }

                        if (n > room)
                            Truncated = true;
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
                return Truncated ? _text + TruncationMarker : _text.ToString();
        }
    }
}
