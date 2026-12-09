using Bazaar.Degradation;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.CredentialBroker.Rotation;

/// <summary>
/// At host start, asks every registered rotation class that can recover to finish or roll back the candidates the durable log still shows
/// open (doc 48 section 10: a restart never forgets a staged candidate). A class that cannot recover now (no database yet, a candidate that
/// cannot be reopened) is logged and tried again at the start of its next rotation run. Log lines carry class names and counts only.
/// </summary>
public sealed partial class RotationRecoveryService(IEnumerable<IRotatableSecretClass> classes, ILogger<RotationRecoveryService>? logger = null) : IHostedService
{
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var cls in classes.OfType<IRecoverableRotationClass>())
        {
            var name = (cls as IRotatableSecretClass)?.Name ?? cls.GetType().Name;
            try
            {
                var handled = await cls.RecoverAsync(cancellationToken).ConfigureAwait(false);
                if (handled > 0)
                {
                    LogRecovered(_logger, name, handled);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogNotRecovered(_logger, name, e is PartUnavailableException ? "database unavailable" : e.GetType().Name);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Rotation class {Class}: {Count} staged candidate(s) finished or rolled back after start.")]
    private static partial void LogRecovered(ILogger logger, string @class, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Rotation class {Class} could not recover its staged candidates at start ({Error}); the next run retries.")]
    private static partial void LogNotRecovered(ILogger logger, string @class, string error);

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
