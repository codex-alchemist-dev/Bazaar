using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler;

/// <summary>Runs the sync on its interval while the module is enabled. Idle when disabled or when no store is registered.</summary>
internal sealed partial class IssueFilerWorker(IServiceProvider services, IOptions<IssueFilerOptions> options, ILogger<IssueFilerWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(Math.Clamp(options.Value.SyncIntervalMinutes, 5, 1440));
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        var lastSync = DateTimeOffset.MinValue;
        try
        {
            do
            {
                if (Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetService<IIssueFilerSettingsRefresher>(services) is { } refresher)
                {
                    await refresher.RefreshAsync(stoppingToken).ConfigureAwait(false);
                }

                if (options.Value.Enabled && Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetService<IssueSourcePoller>(services) is { } poller)
                {
                    try
                    {
                        await poller.RunOnceAsync(stoppingToken).ConfigureAwait(false);
                    }
#pragma warning disable CA1031 // A failed pass must not stop the worker; the next tick retries.
                    catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
                    {
                        LogFailed(logger, ex.GetType().Name);
                    }
                }

                if (DateTimeOffset.UtcNow - lastSync >= interval && options.Value.Enabled && Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetService<IssueSyncRunner>(services) is { } runner)
                {
                    lastSync = DateTimeOffset.UtcNow;
                    try
                    {
                        var report = await runner.RunOnceAsync(stoppingToken).ConfigureAwait(false);
                        LogPass(logger, report.Checked, report.Closed, report.Deleted, report.Failed);
                    }
#pragma warning disable CA1031 // A failed pass must not stop the worker; the next tick retries.
                    catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
                    {
                        LogFailed(logger, ex.GetType().Name);
                    }
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Issue filer sync: {Checked} checked, {Closed} closed, {Deleted} deleted, {Failed} failed.")]
    private static partial void LogPass(ILogger logger, int @checked, int closed, int deleted, int failed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Issue filer sync pass failed: {ErrorType}.")]
    private static partial void LogFailed(ILogger logger, string errorType);
}
