using Bazaar.Secrets;
using Bazaar.Server.Identity.GitHubApp;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Identity.Postgres;

/// <summary>The outcome of one copy pass. Failed agents keep their legacy row; the later drop migration refuses while any remain.</summary>
public sealed record LegacyCopyReport(int Copied, int AlreadyCopied, IReadOnlyList<string> Failed);

/// <summary>
/// Step one of retiring the <c>credential</c> table for GitHub App keys (doc 14 "One secret store"): opens each active legacy row with the
/// old sealed store, writes it to <see cref="ISecretStore"/>, reads it back and compares, and only then marks the legacy row copied.
/// Legacy rows are never changed otherwise. A row that cannot be opened is reported and left, never skipped silently.
/// </summary>
public sealed class LegacyGitHubAppKeyCopier(
    IGitHubAppCredentialRows rows,
    IGitHubAppKeyStore legacy,
    SecretStoreGitHubAppKeyStore target,
    TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Copies every active legacy row. Safe to run again: a copy already in the store is verified, not rewritten.</summary>
    public async Task<LegacyCopyReport> CopyAllAsync(CancellationToken cancellationToken)
    {
        var copied = 0;
        var already = 0;
        var failed = new List<string>();
        foreach (var agent in await rows.ListActiveAgentsAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                var source = await legacy.GetAppAsync(agent, cancellationToken).ConfigureAwait(false);
                var existing = await TryReadAsync(agent, cancellationToken).ConfigureAwait(false);
                if (existing is null)
                {
                    await target.SetAppAsync(agent, source, cancellationToken).ConfigureAwait(false);
                    existing = await TryReadAsync(agent, cancellationToken).ConfigureAwait(false);
                    if (existing is null || existing.AppId != source.AppId || existing.PrivateKeyPem != source.PrivateKeyPem)
                    {
                        throw new InvalidOperationException("The copy did not read back equal to the source.");
                    }

                    copied++;
                }
                else
                {
                    already++;
                }

                await rows.MarkCopiedAsync(agent, _time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The agent id and the exception type only: never a value or an inner message.
                failed.Add($"{agent} ({ex.GetType().Name})");
            }
        }

        return new LegacyCopyReport(copied, already, failed);
    }

    private async Task<GitHubAppCredentials?> TryReadAsync(string agent, CancellationToken ct)
    {
        try
        {
            return await target.GetAppAsync(agent, ct).ConfigureAwait(false);
        }
        catch (GitHubAppKeyNotFoundException)
        {
            return null;
        }
    }
}

/// <summary>Runs the copy once at start (nothing when the secret store is off) and logs the counts. Failures are logged by agent id only (never a value) and do not stop the host.</summary>
public sealed partial class LegacyGitHubAppKeyCopyService(LegacyGitHubAppKeyCopier? copier, ILogger<LegacyGitHubAppKeyCopyService> logger) : IHostedService
{
    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (copier is null)
        {
            return;
        }

        var report = await copier.CopyAllAsync(cancellationToken).ConfigureAwait(false);
        if (report.Failed.Count > 0)
        {
            LogFailed(report.Failed.Count, string.Join(", ", report.Failed));
        }
        else
        {
            LogCopied(report.Copied, report.AlreadyCopied);
        }
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Error, Message = "Copying GitHub App keys into the secret store failed for {Count} agent(s): {Agents}. Their legacy rows are kept.")]
    private partial void LogFailed(int count, string agents);

    [LoggerMessage(Level = LogLevel.Information, Message = "GitHub App keys copied into the secret store: {Copied} new, {Already} already there.")]
    private partial void LogCopied(int copied, int already);
}
