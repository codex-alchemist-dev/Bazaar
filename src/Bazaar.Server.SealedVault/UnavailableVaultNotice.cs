using Bazaar.Degradation;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.SealedVault;

/// <summary>
/// Writes one operator line at start when the sealed Vault is unavailable (no git engine, or no mount root). It never fails the start and logs
/// the reason only, never exception text. The Vault stays sealed: every call refuses (<see cref="UnavailableSealedGitProvider"/>).
/// </summary>
internal sealed class UnavailableVaultNotice(ILogger<UnavailableVaultNotice>? logger, DegradedPart part) : IHostedService
{
    private static readonly Action<ILogger, string, Exception?> _notice = LoggerMessage.Define<string>(
        LogLevel.Warning,
        new EventId(1, nameof(UnavailableVaultNotice)),
        "Vault unavailable: {Reason}. Vault calls fail closed; nothing is read or written in the clear.");

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (logger is not null)
        {
            _notice(logger, part.Reason, null);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
