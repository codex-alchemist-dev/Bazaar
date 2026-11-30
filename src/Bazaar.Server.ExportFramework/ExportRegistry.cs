using System.Security.Cryptography;
using Bazaar.Server.Security.Audit;
using Cdax.Core;

namespace Bazaar.Server.ExportFramework;

/// <summary>
/// The export registry (doc 76 section 5.3). It checks the request, then the requester's rights, then the scope and the token, and
/// only then calls the provider. Every refusal, a provider that throws and an oversized or hostile output are results with an error
/// code, never exceptions. Agents export nothing (doc 44 section 4.1), whatever the access policy says. Runs are independent: nothing
/// is shared between them but the stores.
/// </summary>
public sealed class ExportRegistry : IExportRegistry
{
    private readonly Dictionary<string, IExportProvider> _providers;
    private readonly IExportRunStore _runs;
    private readonly IExportFileStore _files;
    private readonly IExportAccessPolicy _access;
    private readonly ISnapshotSigner _signer;
    private readonly IExportDataSource _data;
    private readonly ExportFrameworkOptions _options;
    private readonly TimeProvider _clock;
    private readonly ExportAudit _audit;

    /// <summary>
    /// Creates the registry. A null <paramref name="access"/> means no policy is installed, so only the refusal applies: every request
    /// is refused (fail closed). A null <paramref name="signer"/> is the fail-closed <see cref="NullSnapshotSigner"/>. A null
    /// <paramref name="data"/> serves no records. The first provider with an id wins; an empty id is ignored.
    /// </summary>
    public ExportRegistry(
        IEnumerable<IExportProvider> providers,
        IExportRunStore runs,
        IExportFileStore files,
        IAuditLog audit,
        IExportAccessPolicy? access,
        ISnapshotSigner? signer,
        IExportDataSource? data,
        ExportFrameworkOptions options,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(audit);
        _providers = new Dictionary<string, IExportProvider>(StringComparer.Ordinal);
        foreach (var provider in providers)
        {
            if (!string.IsNullOrEmpty(provider.Id))
            {
                _providers.TryAdd(provider.Id, provider);
            }
        }

        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _access = access ?? DenyAllAccess.Instance;
        _signer = signer ?? NullSnapshotSigner.Instance;
        _data = data ?? NoRecords.Instance;
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? TimeProvider.System;
        _audit = new ExportAudit(audit, _clock);
    }

    /// <inheritdoc />
    public IReadOnlyList<ExportProviderInfo> List() =>
    [
        .. _providers.Values
            .OrderBy(p => p.Id, StringComparer.Ordinal)
            .Select(p => new ExportProviderInfo(p.Id, p.FormatVersion, p.SupportsRoundTrip, p.SupportedScopes)),
    ];

    /// <summary>The registered providers, for the health contract's self-test.</summary>
    internal IReadOnlyCollection<IExportProvider> Providers => _providers.Values;

    /// <inheritdoc />
    public async ValueTask<ExportResult> RunAsync(ExportRequest request, CancellationToken ct)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.ProviderId) || request.Requester is null || request.Scope is null
            || request.Parameters is null || !request.Scope.IsWellFormed())
        {
            return Error(Guid.Empty, request?.ProviderId ?? string.Empty, string.Empty, ExportErrorCodes.InvalidRequest, "The request is incomplete or the scope is malformed.");
        }

        var runId = Guid.NewGuid();
        var started = _clock.GetUtcNow();

        if (!_providers.TryGetValue(request.ProviderId, out var provider))
        {
            return await RefuseAsync(runId, started, request, string.Empty, ExportErrorCodes.UnknownProvider, "No provider with that id is registered.", ct).ConfigureAwait(false);
        }

        // Rights first. Agents export nothing, and the policy is never asked about one. A policy that throws or is absent refuses.
        if (request.Requester.Kind == PrincipalKind.Agent || !await IsAllowedAsync(request, ct).ConfigureAwait(false))
        {
            return await RefuseAsync(runId, started, request, provider.FormatVersion, ExportErrorCodes.Forbidden, "The requester may not export this scope.", ct).ConfigureAwait(false);
        }

        request.Scope.TryGetKind(out var scopeKind);
        if (!provider.SupportedScopes.HasFlag(scopeKind))
        {
            return await RefuseAsync(runId, started, request, provider.FormatVersion, ExportErrorCodes.ScopeUnsupported, "The provider does not serve this scope kind.", ct).ConfigureAwait(false);
        }

        if (request.IncludeRoundTripToken && !provider.SupportsRoundTrip)
        {
            return await RefuseAsync(runId, started, request, provider.FormatVersion, ExportErrorCodes.RoundTripUnsupported, "The provider cannot round trip.", ct).ConfigureAwait(false);
        }

        // From here the run is real: it is recorded and audited before the provider is called, and an audit failure stops it.
        var record = NewRecord(runId, provider, request, started, ExportRunState.Running);
        try
        {
            await _runs.SaveAsync(record, ct).ConfigureAwait(false);
            await _audit.StartedAsync(runId, request, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Error(runId, provider.Id, provider.FormatVersion, ExportErrorCodes.AuditUnavailable, "The run could not be recorded.");
        }

        string? tokenText = null;
        Guid? tokenId = null;
        if (request.IncludeRoundTripToken)
        {
            var token = new RoundTripToken(Guid.NewGuid(), runId.ToString("D"), provider.Id, started, started.AddDays(_options.RoundTripTokenTtlDays));
            var (text, _) = await RoundTripTokenCodec.IssueAsync(token, _signer, ct).ConfigureAwait(false);
            if (text is null)
            {
                return await FailAsync(record, ExportErrorCodes.TokenUnavailable, "No signed token could be issued, so nothing was exported.", ct).ConfigureAwait(false);
            }

            tokenText = text;
            tokenId = token.TokenId;
            try
            {
                await _audit.TokenIssuedAsync(runId, request, token, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return await FailAsync(record, ExportErrorCodes.AuditUnavailable, "The token could not be recorded.", ct).ConfigureAwait(false);
            }

        }

        var context = new ExportContext(runId.ToString("D"), request, _data, tokenText);
        List<ExportFileRef> produced;
        try
        {
            produced = await WriteOutputAsync(runId, provider, context, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await CleanUpAsync(runId).ConfigureAwait(false);
            await SaveQuietlyAsync(record with { State = ExportRunState.Incomplete, FinishedAt = _clock.GetUtcNow() }).ConfigureAwait(false);
            throw;
        }
        catch (ExportAbortException abort)
        {
            return await FailAsync(record, abort.Code, abort.Message, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Only the type name leaves: a provider's message may carry record text.
            return await FailAsync(record, ExportErrorCodes.ProviderFailed, $"The provider failed ({ex.GetType().Name}).", ct).ConfigureAwait(false);
        }

        var checkedCode = await CheckArchivesAsync(runId, produced, ct).ConfigureAwait(false);
        if (checkedCode is not null)
        {
            return await FailAsync(record, checkedCode, "An output archive failed the outbound check.", ct).ConfigureAwait(false);
        }

        try
        {
            await _audit.CompletedAsync(runId, request, produced, tokenId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return await FailAsync(record, ExportErrorCodes.AuditUnavailable, "The completed run could not be recorded.", ct).ConfigureAwait(false);
        }

        var done = record with { State = ExportRunState.Complete, Files = produced, TokenId = tokenId, FinishedAt = _clock.GetUtcNow() };
        await SaveQuietlyAsync(done).ConfigureAwait(false);
        return new ExportResult(true, runId.ToString("D"), provider.Id, provider.FormatVersion, produced, tokenText, null, null);
    }

    /// <summary>Removes the files of runs that finished before the retention window (<c>export.retention_hours</c>). Returns how many runs were purged.</summary>
    public async ValueTask<int> PurgeExpiredAsync(CancellationToken ct)
    {
        var cutoff = _clock.GetUtcNow().AddHours(-_options.RetentionHours);
        var expired = await _runs.ListFinishedBeforeAsync(cutoff, ct).ConfigureAwait(false);
        foreach (var run in expired)
        {
            await _files.DeleteRunAsync(run.RunId, ct).ConfigureAwait(false);
        }

        return expired.Count;
    }

    private async ValueTask<bool> IsAllowedAsync(ExportRequest request, CancellationToken ct)
    {
        try
        {
            return await _access.CanExportAsync(request.Requester, request.Scope, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    private async Task<List<ExportFileRef>> WriteOutputAsync(Guid runId, IExportProvider provider, ExportContext context, CancellationToken ct)
    {
        var finished = new List<ExportFileRef>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? path = null;
        string mediaType = string.Empty;
        Stream? stream = null;
        IncrementalHash? hash = null;
        long fileBytes = 0;
        long total = 0;

        async ValueTask CloseAsync()
        {
            if (stream is null || hash is null || path is null)
            {
                return;
            }

            await stream.DisposeAsync().ConfigureAwait(false);
            finished.Add(new ExportFileRef(path, mediaType, fileBytes, Convert.ToHexStringLower(hash.GetHashAndReset())));
            hash.Dispose();
            stream = null;
            hash = null;
            path = null;
        }

        try
        {
            await foreach (var chunk in provider.GenerateAsync(context, ct).ConfigureAwait(false))
            {
                if (!ExportPaths.IsSafe(chunk.Path))
                {
                    throw new ExportAbortException(ExportErrorCodes.InvalidOutputPath, "A provider file path is not a safe relative path.");
                }

                if (!string.Equals(chunk.Path, path, StringComparison.Ordinal))
                {
                    await CloseAsync().ConfigureAwait(false);
                    if (!seen.Add(chunk.Path))
                    {
                        throw new ExportAbortException(ExportErrorCodes.InvalidOutputPath, "A provider wrote the same file path twice.");
                    }

                    path = chunk.Path;
                    mediaType = string.IsNullOrWhiteSpace(chunk.MediaType) ? "application/octet-stream" : chunk.MediaType;
                    fileBytes = 0;
                    hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    stream = await OpenAsync(runId, path, ct).ConfigureAwait(false);
                }

                total += chunk.Data.Length;
                if (total > _options.MaxRunBytes)
                {
                    throw new ExportAbortException(ExportErrorCodes.RunTooLarge, "The run is larger than export.max_run_bytes.");
                }

                hash!.AppendData(chunk.Data.Span);
                await stream!.WriteAsync(chunk.Data, ct).ConfigureAwait(false);
                fileBytes += chunk.Data.Length;
            }

            await CloseAsync().ConfigureAwait(false);
        }
        catch
        {
            if (stream is not null)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }

            hash?.Dispose();
            await CleanUpAsync(runId).ConfigureAwait(false);
            throw;
        }

        if (finished.Count == 0)
        {
            throw new ExportAbortException(ExportErrorCodes.NoOutput, "The provider produced no file.");
        }

        return finished;
    }

    private async ValueTask<Stream> OpenAsync(Guid runId, string path, CancellationToken ct)
    {
        try
        {
            return await _files.CreateAsync(runId, path, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new ExportAbortException(ExportErrorCodes.StorageFailed, "The file store refused the file.");
        }
    }

    private async ValueTask<string?> CheckArchivesAsync(Guid runId, List<ExportFileRef> produced, CancellationToken ct)
    {
        foreach (var file in produced.Where(OutboundArchiveCheck.IsArchive))
        {
            var stream = await _files.OpenReadAsync(runId, file.Path, ct).ConfigureAwait(false);
            if (stream is null)
            {
                return ExportErrorCodes.StorageFailed;
            }

            await using (stream.ConfigureAwait(false))
            {
                var code = OutboundArchiveCheck.Check(stream, file.Bytes, _options);
                if (code is not null)
                {
                    return code;
                }
            }
        }

        return null;
    }

    private async ValueTask<ExportResult> RefuseAsync(
        Guid runId, DateTimeOffset started, ExportRequest request, string formatVersion, string code, string detail, CancellationToken ct)
    {
        var record = new ExportRunRecord(
            runId, request.ProviderId, formatVersion, request.Requester, request.Scope.Kind, request.Scope.ScopeId,
            ExportRunState.Failed, [], null, started, _clock.GetUtcNow(), code);
        await SaveQuietlyAsync(record).ConfigureAwait(false);
        try
        {
            await _audit.FailedAsync(runId, request.ProviderId, request.Requester, request.Scope, code, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The refusal stands even when it cannot be audited: refusing is the safe outcome.
        }

        return Error(runId, request.ProviderId, formatVersion, code, detail);
    }

    private async ValueTask<ExportResult> FailAsync(ExportRunRecord record, string code, string detail, CancellationToken ct)
    {
        await CleanUpAsync(record.RunId).ConfigureAwait(false);
        await SaveQuietlyAsync(record with { State = ExportRunState.Failed, Files = [], FinishedAt = _clock.GetUtcNow(), ErrorCode = code }).ConfigureAwait(false);
        try
        {
            await _audit.FailedAsync(record.RunId, record.ProviderId, record.Requester, new ExportScope(record.ScopeKind, record.ScopeId), code, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The failure result is returned either way.
        }

        return Error(record.RunId, record.ProviderId, record.FormatVersion, code, detail);
    }

    private async ValueTask CleanUpAsync(Guid runId)
    {
        try
        {
            await _files.DeleteRunAsync(runId, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Retention removes what a failed clean-up leaves behind.
        }
    }

    private async ValueTask SaveQuietlyAsync(ExportRunRecord record)
    {
        try
        {
            await _runs.SaveAsync(record, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The result is still returned; the audit entry is the evidence.
        }
    }

    private static ExportRunRecord NewRecord(Guid runId, IExportProvider provider, ExportRequest request, DateTimeOffset started, ExportRunState state) =>
        new(runId, provider.Id, provider.FormatVersion, request.Requester, request.Scope.Kind, request.Scope.ScopeId, state, [], null, started, null, null);

    private static ExportResult Error(Guid runId, string providerId, string formatVersion, string code, string detail) =>
        new(false, runId == Guid.Empty ? string.Empty : runId.ToString("D"), providerId, formatVersion, [], null, code, detail);

    private sealed class ExportAbortException(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    private sealed class DenyAllAccess : IExportAccessPolicy
    {
        public static DenyAllAccess Instance { get; } = new();

        public ValueTask<bool> CanExportAsync(Principal requester, ExportScope scope, CancellationToken ct) => ValueTask.FromResult(false);
    }

    private sealed class NoRecords : IExportDataSource
    {
        public static NoRecords Instance { get; } = new();

        public async IAsyncEnumerable<ExportRow> ReadAsync(string dataset, ExportScope scope, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask.ConfigureAwait(false);
            yield break;
        }
    }
}
