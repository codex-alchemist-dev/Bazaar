using Bazaar.Host.Database;
using Bazaar.Server.DataVolume;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Providers;

namespace Bazaar.Server.Host.Startup;

/// <summary>
/// Doc 03 startup steps, run before the other hosted services: verify the data volume when a guard is registered (doc 63
/// section 5; a refusal stops the host with exit code 78 before the lock is taken), then take the instance lock (a second instance exits with one log line),
/// check the schema, check that the host KEK opens the keys already stored (step 4a), probe providers. The schema gate is a seam; M1's runner plugs in through <see cref="ISchemaGate"/>.
/// </summary>
public sealed partial class StartupSequence(
    IInstanceLock instanceLock,
    ISchemaGate schemaGate,
    ProviderCapabilityReport providers,
    IOptions<BazaarReadinessOptions> readiness,
    HostState state,
    HostExitCode exitCode,
    IHostApplicationLifetime lifetime,
    ILogger<StartupSequence> logger,
    IEnumerable<IDataVolumeGuard>? dataVolumeGuards = null,
    IKekCustodyCheck? kekCustody = null,
    InstanceLockHandoff? handoff = null,
    TimeProvider? time = null) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var guard in dataVolumeGuards ?? [])
        {
            try
            {
                await guard.VerifyAsync(cancellationToken);
            }
            catch (DataVolumeRefusedException refusal)
            {
                // Fail closed: nothing after this step runs, so no lock is taken and no schema is touched.
                LogDataVolumeRefused(logger, refusal.Code, refusal.Message);
                exitCode.Value = DataVolumeRefusedException.ExitCode;
                lifetime.StopApplication();
                return;
            }
        }

        try
        {
            if (!await InstanceLockHandoff.AcquireAsync(instanceLock, handoff?.Wait ?? TimeSpan.Zero, time ?? TimeProvider.System, cancellationToken))
            {
                LogSecondInstance(logger);
                exitCode.Value = 1;
                lifetime.StopApplication();
                throw new StartupRefusedException("another Bazaar.Server instance holds the instance lock for this database");
            }

            await schemaGate.EnsureCurrentAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not StartupRefusedException && !cancellationToken.IsCancellationRequested && StartupFailure.TryDescribe(ex, out var reason))
        {
            // A refusal is an expected outcome: one log line and exit code 1, not an unhandled-exception crash. Throwing (not just stopping the
            // application) keeps the later hosted services, such as the recovery sweep and the listeners, from running against a database this build must not touch.
            LogStartRefused(logger, reason);
            exitCode.Value = 1;
            lifetime.StopApplication();
            throw new StartupRefusedException(reason);
        }

        // The KEK must be the one this database's keys were wrapped under. A wrong or unmounted data root gives a different (or freshly
        // made) key file: the host would run, fail every encrypted read and write, and still report ready.
        if (kekCustody is not null && await kekCustody.CheckAsync(cancellationToken) is { Matches: false } custody)
        {
            LogKekCustodyRefused(logger, custody.Stored);
            exitCode.Value = 1;
            lifetime.StopApplication();
            return;
        }

        var entries = providers.Entries;
        foreach (var entry in entries)
        {
            if (entry.Role == ProviderRole.ServiceHost && !entry.Status.Usable)
            {
                LogServiceHostUnusable(logger, entry.Kind, entry.Status.Reason ?? "unusable");
                continue;
            }

            LogProvider(logger, entry);
        }

        // With no usable service host the host still runs, but nothing restarts it after a crash and nothing starts it at boot (doc 03).
        // That is an operator state, so it is one warning line rather than a provider line at information level.
        if (!entries.Any(e => e.Role == ProviderRole.ServiceHost && e.Status.Usable))
        {
            LogNoServiceManager(logger);
        }

        var missing = providers.MissingRequiredRoles(readiness.Value.RequiredRoles);
        if (missing.Count > 0)
        {
            throw new InvalidOperationException("Required provider roles are not usable: " + string.Join(", ", missing.Select(r => r.SettingName())));
        }

        state.MarkStarted();
    }

    public async Task StopAsync(CancellationToken cancellationToken) => await instanceLock.DisposeAsync();

    [LoggerMessage(Level = LogLevel.Critical, Message = "Another Bazaar.Server instance holds the instance lock for this database; exiting.")]
    private static partial void LogSecondInstance(ILogger logger);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Startup refused: {Reason}")]
    private static partial void LogStartRefused(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Data volume check refused the start ({Code}): {Reason}")]
    private static partial void LogDataVolumeRefused(ILogger logger, string code, string reason);

    [LoggerMessage(Level = LogLevel.Critical, Message = "The host key file does not open the keys stored in this database (tried {Stored}, opened none). The data root is probably not the one this database was set up with, or it is not mounted. Point Bazaar:Host:DataRoot at the right folder or restore its keys folder; a key file made by this start is not the key for this database. Nothing in the database was changed.")]
    private static partial void LogKekCustodyRefused(ILogger logger, int stored);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Entry}")]
    private static partial void LogProvider(ILogger logger, ProviderReportEntry entry);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Service host provider {Kind} is not usable ({Reason}).")]
    private static partial void LogServiceHostUnusable(ILogger logger, string kind, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No service manager is available to this host, so it runs unsupervised: nothing restarts it after a crash and nothing starts it at boot. To run it as a service, install it under systemd (Linux) or as a Windows service.")]
    private static partial void LogNoServiceManager(ILogger logger);
}

/// <summary>Startup step 4: refuse to start unless the database schema matches the build. Throws on mismatch in either direction.</summary>
public interface ISchemaGate
{
    Task EnsureCurrentAsync(CancellationToken ct);
}

/// <summary>Exit code the process returns; set to 1 when startup stops the host on purpose.</summary>
public sealed class HostExitCode
{
    public int Value { get; set; }
}

/// <summary>Startup stopped on purpose (second instance, schema mismatch, database unreachable). The reason is already logged; the process exits with code 1.</summary>
public sealed class StartupRefusedException(string message) : Exception(message);

/// <summary>Turns a startup failure that is an expected refusal into one safe line (never a connection string or a stack trace).</summary>
public static class StartupFailure
{
    public static bool TryDescribe(Exception ex, out string reason)
    {
        switch (ex)
        {
            case Cdax.Database.MigrationException migration:
                reason = migration.Message;
                return true;
            case System.Data.Common.DbException { SqlState: { Length: > 0 } sqlState }:
                reason = $"the database refused the request (SQLSTATE {sqlState})";
                return true;
            case System.Data.Common.DbException or System.IO.IOException or TimeoutException or System.Net.Sockets.SocketException:
                reason = $"the database is unreachable ({ex.GetType().Name})";
                return true;
            default:
                reason = ex.Message;
                return false;
        }
    }
}

/// <summary>
/// Runs the host to its end and returns the process exit code. A stop that was asked for is never a crash: a stop requested while
/// the host is still starting (the second instance, or SIGTERM during start) cancels the start token, so the next hosted service
/// throws <see cref="OperationCanceledException"/> out of <c>RunAsync</c>; and a stop that overruns the shutdown timeout cancels the stop
/// token, so any <c>StopAsync</c> that honours it throws the same way (several at once arrive as one <see cref="AggregateException"/>).
/// Unhandled, either ended the process with SIGABRT (exit 134) instead of the designed exit code. The host is disposed on every path, which closes its listeners.
/// </summary>
public static partial class HostRun
{
    public static async Task<int> RunAsync(IHost host)
    {
        ArgumentNullException.ThrowIfNull(host);

        // Resolve before RunAsync: the container is disposed when the host stops, so resolving afterwards throws.
        var exitCode = host.Services.GetRequiredService<HostExitCode>();
        var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(HostRun).FullName!);
        try
        {
            await host.RunAsync().ConfigureAwait(false);
        }
        catch (StartupRefusedException)
        {
            // Logged by StartupSequence; a deliberate refusal exits with code 1 and no crash dump. A host whose start failed is not stopped
            // by RunAsync, so stop it here: services that already started (the listeners) close their sockets and the instance lock is released.
            await StopQuietlyAsync(host, logger).ConfigureAwait(false);
            return 1;
        }
        catch (Exception ex) when (lifetime.ApplicationStopping.IsCancellationRequested && OnlyCancellations(ex))
        {
            // RunAsync has disposed the host, so its logger providers may already be gone (the Windows event log throws
            // ObjectDisposedException); the designed exit code must not depend on a last log line.
            try
            {
                LogStopCancelled(logger);
            }
            catch (Exception)
            {
                // Best-effort.
            }
        }

        return exitCode.Value;
    }

    private static async Task StopQuietlyAsync(IHost host, ILogger logger)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await host.StopAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Reporting a failed stop must not turn a refused start into an unhandled crash (exit code 0xE0434352, not 1).
            // A logger that cannot write (the Windows event log under a non-interactive launch) is swallowed here.
            try
            {
                LogStopFailed(logger, ex.GetType().Name);
            }
            catch (Exception)
            {
                // Logging is best-effort on this path; the caller still returns the designed exit code.
            }
        }
    }

    private static bool OnlyCancellations(Exception ex) => ex switch
    {
        OperationCanceledException => true,
        AggregateException aggregate => aggregate.InnerExceptions.Count > 0 && aggregate.InnerExceptions.All(OnlyCancellations),
        _ => false,
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Stopping the host after a refused start failed ({Error}); the process exits anyway.")]
    private static partial void LogStopFailed(ILogger logger, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The host stopped before a hosted service finished starting or stopping; work it did not finish is recovered on the next start.")]
    private static partial void LogStopCancelled(ILogger logger);
}
