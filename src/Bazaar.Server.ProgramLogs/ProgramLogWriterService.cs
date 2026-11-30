using Cdax.Annales;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.ProgramLogs;

/// <summary>
/// Drains the program log buffer into the Annales pipeline on a background task. A sink failure is reported on standard error and counted,
/// never thrown, and never logged through <c>ILogger</c> (that would feed the buffer it is draining). On stop the entries still queued are
/// written before the task ends, so a clean shutdown keeps its last lines.
/// </summary>
public sealed class ProgramLogWriterService(ProgramLogBuffer buffer, ProgramLogPipeline pipeline) : BackgroundService
{
    private long _failed;

    /// <summary>The number of entries the pipeline failed to write.</summary>
    public long FailedCount => Interlocked.Read(ref _failed);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var entry in buffer.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                await WriteAsync(entry).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stop requested: fall through to the flush below.
        }

        while (buffer.Reader.TryRead(out var entry))
        {
            await WriteAsync(entry).ConfigureAwait(false);
        }
    }

    private async Task WriteAsync(ProgramLogEntry entry)
    {
        try
        {
            await pipeline.WriteAsync(entry).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Interlocked.Increment(ref _failed);
            Console.Error.WriteLine($"program-logs: write failed ({ex.GetType().FullName}); entries failed so far: {FailedCount}.");
        }
    }
}
