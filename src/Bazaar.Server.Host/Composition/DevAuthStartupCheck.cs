using Bazaar.Server.Security.Audit;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// Runs at start when dev auth is enabled. Resolving the authenticator resolves the token secret, so a bad reference fails the start,
/// a WARNING is logged that the server accepts a local token as owner, and the choice is written to the audit log (<c>devauth.enabled</c>),
/// so the development authenticator is never on silently. When an audit log is registered and refuses the entry, the start fails.
/// </summary>
public sealed partial class DevAuthStartupCheck(
    IConnectionAuthenticator authenticator,
    ILogger<DevAuthStartupCheck> logger,
    IAuditLog? audit = null,
    TimeProvider? time = null) : IHostedService
{
    /// <summary>The audit entry kind written when the development authenticator is switched on.</summary>
    public const string AuditKind = "devauth.enabled";

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (authenticator is not DevTokenAuthenticator)
        {
            throw new InvalidOperationException($"{DevAuthOptions.SectionName} is enabled but another connection authenticator is registered.");
        }

        LogDevAuthOn(logger, DevAuthOptions.SectionName);
        if (audit is not null)
        {
            await audit.AppendAsync(
                new AuditEntry((time ?? TimeProvider.System).GetUtcNow(), "host", AuditKind, "{\"authenticator\":\"dev-token\"}"),
                cancellationToken).ConfigureAwait(false);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dev authentication is ON: one bearer token from {Section} grants the owner principal. Local development only; never expose this server.")]
    private static partial void LogDevAuthOn(ILogger logger, string section);
}
