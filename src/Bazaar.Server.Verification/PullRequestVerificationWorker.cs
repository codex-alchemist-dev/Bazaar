using System.Collections.Concurrent;
using System.Threading.Channels;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.CodingStore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Verification;

/// <summary>
/// Queues pull requests and verifies them one at a time in the background (doc 17: for each PR the server runs a fresh clone). A head commit
/// that already has a check run, or is already queued, is skipped, so a redelivered event does not rebuild. The queue is in memory: a restart
/// loses queued work, and the next event for the same pull request queues it again.
/// </summary>
public sealed partial class PullRequestVerificationWorker : BackgroundService, IPullRequestVerificationTrigger
{
    private readonly Channel<PullRequestEvent> _queue = Channel.CreateBounded<PullRequestEvent>(
        new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });

    private readonly ConcurrentDictionary<string, byte> _pending = new(StringComparer.Ordinal);
    private readonly IPullRequestVerifier _verifier;
    private readonly ICheckRunStore _store;
    private readonly VerificationOptions _options;
    private readonly IVerificationCloneAuth? _auth;
    private readonly IAcceptanceVerdictSink? _acceptance;
    private readonly ILogger<PullRequestVerificationWorker> _logger;

    /// <summary>Creates the worker.</summary>
    public PullRequestVerificationWorker(IPullRequestVerifier verifier, ICheckRunStore store, VerificationOptions options, ILogger<PullRequestVerificationWorker> logger, IVerificationCloneAuth? auth = null, IAcceptanceVerdictSink? acceptance = null)
    {
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        _verifier = verifier;
        _store = store;
        _options = options;
        _logger = logger;
        _auth = auth;
        _acceptance = acceptance;
    }

    /// <inheritdoc />
    public async Task TriggerAsync(PullRequestEvent pullRequest, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pullRequest);
        if (!_options.Enabled || string.IsNullOrWhiteSpace(pullRequest.HeadSha))
        {
            return;
        }

        var key = Key(pullRequest);
        if (!_pending.TryAdd(key, 0))
        {
            return;
        }

        try
        {
            if ((await _store.ListByCommitAsync(pullRequest.HeadSha, ct).ConfigureAwait(false)).Count > 0)
            {
                _pending.TryRemove(key, out _);
                return;
            }

            await _queue.Writer.WriteAsync(pullRequest, ct).ConfigureAwait(false);
        }
        catch
        {
            _pending.TryRemove(key, out _);
            throw;
        }
    }

    /// <summary>Verifies every queued pull request that is waiting now, then returns. Used by the background loop and by tests.</summary>
    public async Task<int> DrainAsync(CancellationToken ct = default)
    {
        var handled = 0;
        while (_queue.Reader.TryRead(out var item))
        {
            await HandleAsync(item, ct).ConfigureAwait(false);
            handled++;
        }

        return handled;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var item in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                await HandleAsync(item, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task HandleAsync(PullRequestEvent item, CancellationToken ct)
    {
        try
        {
            CloneCredential? credential = null;
            string? preflight = null;
            if (_auth is not null)
            {
                var acquired = await _auth.AcquireAsync(item.RepoFullName, ct).ConfigureAwait(false);
                credential = acquired.Credential;
                preflight = acquired.IsAvailable ? null : $"No clone credential is available: {acquired.UnavailableReason}";
                if (preflight is not null)
                {
                    LogUnavailable(_logger, item.RepoFullName, acquired.UnavailableReason ?? "unknown");
                }
            }

            // A forge's pull request ref carries heads that no branch of the base repository names, such as a fork's.
            var result = await _verifier.VerifyAsync(
                new PullRequestVerificationRequest(item.CloneLocation, "origin/" + item.BaseRef, item.HeadSha, item.Number, credential, item.ExtraFetchRefs, preflight), ct).ConfigureAwait(false);
            LogVerified(_logger, item.RepoFullName, item.Number, result.Verdict);
            await ReportToAcceptanceAsync(item, result, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The verifier records its own errors; reaching here means the check run could not be stored. The next event queues it again.
            LogFailed(_logger, ex, item.RepoFullName, item.Number);
        }
        finally
        {
            _pending.TryRemove(Key(item), out _);
        }
    }

    /// <summary>
    /// Tells the task service what the server itself measured, so it can set the pass flags of the gate criteria on the task linked to this pull
    /// request (doc 12, Acceptance contract, PROPOSED). The check run is already recorded, so a failure here is logged and never fails the run:
    /// a named reviewer can still set the flag by hand.
    /// </summary>
    private async Task ReportToAcceptanceAsync(PullRequestEvent item, PullRequestVerificationResult result, CancellationToken ct)
    {
        if (_acceptance is null || result.Verdict != Bazaar.Contracts.Coding.CheckVerdict.Pass)
        {
            return;
        }

        try
        {
            var outcome = await _acceptance.RecordCheckRunAsync(
                new VerifiedCheckRun(item.RepoFullName + "#" + item.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), result.CheckRunId, result.Verdict), ct).ConfigureAwait(false);
            if (outcome.CriteriaPassed > 0)
            {
                LogCriteriaPassed(_logger, item.RepoFullName, item.Number, outcome.CriteriaPassed);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogAcceptanceFailed(_logger, ex, item.RepoFullName, item.Number);
        }
    }

    private static string Key(PullRequestEvent e) => e.RepoFullName + "@" + e.HeadSha;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Verification of {Repo} is unavailable, no clone credential: {Reason}.")]
    private static partial void LogUnavailable(ILogger logger, string repo, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Verified {Repo}#{Number}: set {Count} acceptance criteria.")]
    private static partial void LogCriteriaPassed(ILogger logger, string repo, int number, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not record the check run of {Repo}#{Number} against acceptance criteria; a reviewer can still set them.")]
    private static partial void LogAcceptanceFailed(ILogger logger, Exception exception, string repo, int number);

    [LoggerMessage(Level = LogLevel.Information, Message = "Verified {Repo}#{Number}: {Verdict}.")]
    private static partial void LogVerified(ILogger logger, string repo, int number, string verdict);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Verification of {Repo}#{Number} could not be recorded.")]
    private static partial void LogFailed(ILogger logger, Exception ex, string repo, int number);
}
