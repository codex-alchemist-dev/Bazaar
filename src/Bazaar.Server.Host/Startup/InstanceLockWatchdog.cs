using Bazaar.Host.Database;

namespace Bazaar.Server.Host.Startup;

/// <summary>
/// Keeps the instance lock honest after startup (doc 03: a second instance exits). Re-checks the lock on an interval: a lock lost to a
/// Postgres restart is taken again; if another instance took it meanwhile, this one logs once and stops with exit code 1 instead of
/// running beside it.
/// </summary>
public sealed partial class InstanceLockWatchdog(
    IInstanceLock instanceLock,
    HostState state,
    HostExitCode exitCode,
    IHostApplicationLifetime lifetime,
    ILogger<InstanceLockWatchdog> logger,
    TimeSpan? interval = null) : BackgroundService
{
    internal static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(interval ?? DefaultInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                if (!state.Started)
                {
                    continue;
                }

                if (!await CheckOnceAsync(stoppingToken))
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One check. Returns false once the host was told to stop because another instance owns the lock.</summary>
    internal async Task<bool> CheckOnceAsync(CancellationToken ct)
    {
        InstanceLockStatus status;
        try
        {
            status = await instanceLock.VerifyAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogCheckFailed(logger, ex);
            return true;
        }

        switch (status)
        {
            case InstanceLockStatus.TakenByAnother:
                LogLockTaken(logger);
                exitCode.Value = 1;
                lifetime.StopApplication();
                return false;
            case InstanceLockStatus.DatabaseUnavailable:
                LogUnavailable(logger);
                return true;
            default:
                return true;
        }
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "The instance lock was lost and another Bazaar.Server instance holds it now; stopping this one.")]
    private static partial void LogLockTaken(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The instance lock is not held and the database is unreachable; retrying.")]
    private static partial void LogUnavailable(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Instance lock check failed; retrying.")]
    private static partial void LogCheckFailed(ILogger logger, Exception ex);
}
