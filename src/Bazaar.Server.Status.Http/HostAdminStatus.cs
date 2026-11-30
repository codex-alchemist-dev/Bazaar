using Bazaar.Server.WebAdmin;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Status.Http;

/// <summary>
/// Writes the status view to <see cref="AdminStatusFile"/> every 15 seconds so the resident TUI, a separate process, can show it
/// (doc 58 section 3). A write failure is logged once and retried at the next tick; it never stops the host.
/// </summary>
public sealed partial class AdminStatusFileService(
    IAdminStatusSource source,
    string path,
    TimeProvider time,
    ILogger<AdminStatusFileService> logger) : BackgroundService
{
    public static TimeSpan Interval { get; } = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        var failing = false;
        try
        {
            do
            {
                failing = await WriteOnceAsync(failing, stoppingToken).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutdown.
        }
    }

    /// <summary>One write. Returns whether the write is now failing, so the caller logs a streak once.</summary>
    public async Task<bool> WriteOnceAsync(bool wasFailing, CancellationToken ct)
    {
        try
        {
            var view = await source.GetAsync(ct).ConfigureAwait(false);
            AdminStatusFile.Write(path, view, time.GetUtcNow());
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (!wasFailing)
            {
                LogWriteFailed(logger, error);
            }

            return true;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The server status file could not be written; the resident TUI will show the server as not reporting.")]
    private static partial void LogWriteFailed(ILogger logger, Exception error);
}
