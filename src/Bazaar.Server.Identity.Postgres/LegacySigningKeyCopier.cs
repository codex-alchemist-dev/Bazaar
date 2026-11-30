using Bazaar.Secrets;
using Bazaar.Server.Identity.Signing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Identity.Postgres;

/// <summary>Marks a legacy signing key row as copied. Implemented by <see cref="PostgresSigningKeyStore"/>.</summary>
public interface ILegacySigningKeyMarker
{
    /// <summary>Sets the copy marker on the row.</summary>
    ValueTask MarkCopiedAsync(Guid dekId, DateTimeOffset copiedAt, CancellationToken cancellationToken = default);
}

/// <summary>
/// Step one of retiring <c>soul_dek</c> for the access-token signing key (doc 14 "One secret store"): copies each legacy row's wrap into
/// <see cref="ISecretStore"/> and its timings into <see cref="ISigningKeyIndex"/>, reads the wrap back and compares, then marks the
/// legacy row. The wraps are not opened, so no KEK is needed. Legacy rows are never changed otherwise; a second pass verifies only.
/// </summary>
public sealed class LegacySigningKeyCopier(
    ISigningKeyStore legacy,
    ILegacySigningKeyMarker marker,
    ISigningKeyIndex index,
    ISecretStore secrets,
    TimeProvider? time = null)
{
    private static readonly HostCaller _caller = new(Bazaar.Server.Identity.GitHubApp.SecretStoreGitHubAppKeyStore.Component);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Copies every legacy row of the scope that still has a wrap.</summary>
    public async Task<LegacyCopyReport> CopyAllAsync(string scope, CancellationToken cancellationToken)
    {
        var copied = 0;
        var already = 0;
        var failed = new List<string>();
        var now = _time.GetUtcNow();
        foreach (var row in await legacy.ListAsync(scope, cancellationToken).ConfigureAwait(false))
        {
            // A cleared row has no key left to carry and nothing to verify.
            if (row.WrappedDek is null)
            {
                continue;
            }

            try
            {
                var name = SecretStoreSigningKeyStore.NameFor(row.DekId);
                var present = await ReadAsync(name, cancellationToken).ConfigureAwait(false);
                if (present is null)
                {
                    using var value = new SecretValue(row.WrappedDek);
                    await secrets.PutAsync(_caller, SecretScope.Installation, name, value, cancellationToken).ConfigureAwait(false);
                    present = await ReadAsync(name, cancellationToken).ConfigureAwait(false);
                    copied++;
                }
                else
                {
                    already++;
                }

                if (present is null || !present.AsSpan().SequenceEqual(row.WrappedDek))
                {
                    throw new InvalidOperationException("The copy did not read back equal to the source.");
                }

                await index.InsertCopiedAsync(new SigningKeyIndexRow(row.DekId, row.Scope, row.KekId, row.CreatedAt, row.RetiredAt), now, cancellationToken).ConfigureAwait(false);
                await marker.MarkCopiedAsync(row.DekId, now, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The key id and the exception type only: never a value or an inner message.
                failed.Add($"{row.DekId:N} ({ex.GetType().Name})");
            }
        }

        return new LegacyCopyReport(copied, already, failed);
    }

    private async Task<byte[]?> ReadAsync(SecretName name, CancellationToken ct)
    {
        try
        {
            using var value = await secrets.GetAsync(_caller, SecretScope.Installation, name, new SecretPurpose(SecretStoreSigningKeyStore.ReadPurposeValue), ct).ConfigureAwait(false);
            return value.Bytes.ToArray();
        }
        catch (SecretNotFoundException)
        {
            return null;
        }
    }
}

/// <summary>Runs the signing key copy once at start (nothing when the secret store is off). Failures are logged by key id only and do not stop the host.</summary>
public sealed partial class LegacySigningKeyCopyService(LegacySigningKeyCopier? copier, ILogger<LegacySigningKeyCopyService> logger) : IHostedService
{
    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (copier is null)
        {
            return;
        }

        var report = await copier.CopyAllAsync(AccessTokenSigner.Scope, cancellationToken).ConfigureAwait(false);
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

    [LoggerMessage(Level = LogLevel.Error, Message = "Copying signing keys into the secret store failed for {Count} key(s): {Keys}. Their legacy rows are kept.")]
    private partial void LogFailed(int count, string keys);

    [LoggerMessage(Level = LogLevel.Information, Message = "Signing keys copied into the secret store: {Copied} new, {Already} already there.")]
    private partial void LogCopied(int copied, int already);
}
