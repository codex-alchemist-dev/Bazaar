using System.Text.Json;
using System.Text.RegularExpressions;
using Cdax.Kodo.Sentinel;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Kodo.Sentinel;

/// <summary>
/// Carries out the commands the server's Responder drops into the command folder (doc 46 sections 5.2, 14.5 and 16). The Responder has
/// already had the owner's signed approval; the sentinel never trusts that and checks only what it can: a file name that is a random id, a
/// small file, a known control. <c>restart</c> stops the Kodo child so the run loop starts it again with the backoff schedule.
/// <c>rollback</c> asks the slot switcher to return to the previous verified slot and, only when it did, stops the child so it starts from that
/// slot. Every command writes one journal line, which the server's audit relay carries into the audit log. A handled or rejected file is deleted.
/// </summary>
public sealed partial class SentinelCommandWatcher(
    string dataRoot,
    Func<CancellationToken, Task<PromotionOutcome>> rollBack,
    IKodoStopper stopper,
    ISentinelJournal journal,
    TimeProvider time,
    ILogger<SentinelCommandWatcher> logger,
    Func<byte[], CancellationToken, Task<PromotionOutcome>>? promote = null,
    IKodoHandoff? handoff = null) : BackgroundService
{
    /// <summary>The command folder inside the data root. Matches the server's <c>FileSentinelCommandChannel</c>.</summary>
    public const string FolderName = "kodo.sentinel.commands";

    /// <summary>The journal kind of every command line.</summary>
    public const string JournalKind = "sentinel.command";

    private const int _maxFileBytes = 4096;
    private static readonly TimeSpan _poll = TimeSpan.FromSeconds(1);

    [GeneratedRegex("^[0-9a-f]{32}\\.json$", RegexOptions.CultureInvariant)]
    private static partial Regex CommandFileName();

    private string Folder => Path.Combine(Path.GetFullPath(dataRoot), FolderName);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(_poll, time);
        try
        {
            do
            {
                try
                {
                    await ProcessPendingAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    LogPollFailed(logger, error.GetType().Name);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    /// <summary>Handles every waiting command, oldest file first. Public so a test can run one pass.</summary>
    public async Task ProcessPendingAsync(CancellationToken cancellationToken)
    {
        if (!Directory.Exists(Folder))
        {
            return;
        }

        foreach (string path in Directory.EnumerateFiles(Folder, "*.json").OrderBy(File.GetCreationTimeUtc).ThenBy(p => p, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            (string cause, string detail) = await HandleAsync(path, cancellationToken).ConfigureAwait(false);
            Journal(cause, detail);
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
                // Handled already; a stale file is retried next pass and journalled again as a duplicate at worst.
            }
        }
    }

    private async Task<(string Cause, string Detail)> HandleAsync(string path, CancellationToken cancellationToken)
    {
        if (!CommandFileName().IsMatch(Path.GetFileName(path)))
        {
            return ("command_rejected", "unexpected file name");
        }

        string? control;
        byte[]? pointer = null;
        try
        {
            var info = new FileInfo(path);
            if (info.Length is 0 or > _maxFileBytes)
            {
                return ("command_rejected", "bad size");
            }

            using JsonDocument doc = JsonDocument.Parse(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false));
            control = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("control", out JsonElement c) && c.ValueKind == JsonValueKind.String
                ? c.GetString()
                : null;
            if (control == "promote" && doc.RootElement.TryGetProperty("pointer", out JsonElement p) && p.ValueKind == JsonValueKind.String)
            {
                try
                {
                    pointer = Convert.FromBase64String(p.GetString() ?? "");
                }
                catch (FormatException)
                {
                    pointer = null;
                }
            }
        }
        catch (JsonException)
        {
            return ("command_rejected", "not valid JSON");
        }

        switch (control)
        {
            case "restart":
                return stopper.StopCurrent()
                    ? ("restart_requested", "Kodo was stopped on request; the run loop starts it again.")
                    : ("restart_skipped", "Kodo was not running; the run loop is already starting it.");
            case "rollback":
                PromotionOutcome outcome = await rollBack(cancellationToken).ConfigureAwait(false);
                if (outcome == PromotionOutcome.RolledBack)
                {
                    stopper.StopCurrent();
                    return (SentinelCauses.OperatorRollback, "switched to the previous slot; Kodo restarts from it");
                }

                return ("rollback_rejected", outcome == PromotionOutcome.RollbackBlocked ? "the pointer could not be written" : "no verified previous slot");
            case "promote":
                if (promote is null || pointer is null)
                {
                    return ("command_rejected", promote is null ? "promotion is not enabled" : "no candidate pointer");
                }

                // The switcher verifies the pointer, swaps, runs probation and rolls back on failure (doc 46 6.3 and 7.8).
                PromotionOutcome promoted;
                try
                {
                    promoted = await promote(pointer, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    handoff?.CompleteHandoff();
                    throw;
                }

                if (promoted == PromotionOutcome.Promoted)
                {
                    stopper.StopCurrent();
                }

                // A switch that did not promote ends here too: the old slot has already stopped for the handoff, so the run loop
                // must start the slot the pointer names now (the previous one after a rollback).
                handoff?.CompleteHandoff();

                return ("promotion_" + promoted.ToString().ToLowerInvariant(), "an owner-approved update was applied through the sentinel");
            default:
                return ("command_rejected", "unknown control");
        }
    }

    private void Journal(string cause, string detail)
    {
        try
        {
            journal.Append(new SentinelJournalEvent(time.GetUtcNow(), JournalKind, null, null, cause, detail));
        }
        catch (IOException error)
        {
            LogJournalFailed(logger, error.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The command folder could not be read ({Error}); trying again.")]
    private static partial void LogPollFailed(ILogger logger, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A command journal line could not be written ({Error}).")]
    private static partial void LogJournalFailed(ILogger logger, string error);
}
