using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Mail.Delivery;

/// <summary>
/// The durable outbound store's settings (docs/design/22-email-subsystem.md, "Durable outbound store and the Sent copy", PROPOSED). Values are
/// clamped to a safe range by <see cref="Normalized"/>: an operator may tighten or loosen within it, never switch the cap or the batch off.
/// </summary>
public sealed class OutboundOptions
{
    /// <summary>Attempts before a message is given up (failed, and reported by the module health). Default 8, range 1 to 50.</summary>
    public int MaxAttempts { get; set; } = 8;

    /// <summary>The wait after the first failed attempt; it doubles each time. Default 30 seconds, range 1 second to 1 hour.</summary>
    public TimeSpan BackoffBase { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The longest wait between attempts. Default 1 hour, range 1 second to 1 day.</summary>
    public TimeSpan BackoffMax { get; set; } = TimeSpan.FromHours(1);

    /// <summary>How long a claimed send may stay in flight before another worker may claim it. Default 5 minutes, range 10 seconds to 1 hour.</summary>
    public TimeSpan Lease { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The most rows one worker pass handles. Default 20, range 1 to 500.</summary>
    public int BatchLimit { get; set; } = 20;

    /// <summary>The wait between worker passes. Default 30 seconds, range 1 second to 1 hour.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>A copy of these settings with every value inside its range.</summary>
    public OutboundOptions Normalized() => new()
    {
        MaxAttempts = Math.Clamp(MaxAttempts, 1, 50),
        BackoffBase = Clamp(BackoffBase, TimeSpan.FromSeconds(1), TimeSpan.FromHours(1)),
        BackoffMax = Clamp(BackoffMax, TimeSpan.FromSeconds(1), TimeSpan.FromDays(1)),
        Lease = Clamp(Lease, TimeSpan.FromSeconds(10), TimeSpan.FromHours(1)),
        BatchLimit = Math.Clamp(BatchLimit, 1, 500),
        Interval = Clamp(Interval, TimeSpan.FromSeconds(1), TimeSpan.FromHours(1)),
    };

    /// <summary>The wait before the next attempt after attempt number <paramref name="attempt"/> (1 based) failed.</summary>
    public TimeSpan Backoff(int attempt)
    {
        var exponent = Math.Clamp(attempt - 1, 0, 30);
        var ticks = BackoffBase.Ticks * Math.Pow(2, exponent);
        return ticks >= BackoffMax.Ticks ? BackoffMax : TimeSpan.FromTicks((long)ticks);
    }

    private static TimeSpan Clamp(TimeSpan value, TimeSpan min, TimeSpan max) => value < min ? min : value > max ? max : value;
}

/// <summary>What one claimed send came to.</summary>
public enum OutboundAttemptOutcome
{
    /// <summary>The key was not claimable: not due, in flight, already sent, failed or out of attempts.</summary>
    NotClaimed,

    /// <summary>The back end took the message and the Sent copy was written.</summary>
    Sent,

    /// <summary>Put back for a later attempt.</summary>
    Retry,

    /// <summary>Held without using an attempt (needs approval, no back end, or a send gate is closed).</summary>
    Held,

    /// <summary>Given up for good.</summary>
    Failed,
}

/// <summary>The result of one worker pass. Counts only.</summary>
public sealed record OutboundSweepResult(int Attempted, int Sent, int Failed, int Errors, OutboundBacklog Backlog);

/// <summary>
/// The send half of the durable outbound store: persist a submission, claim it, send it once per key through the back end, and mark it sent
/// (which writes the Sent copy) or back for a retry with backoff, or failed once the attempts are used. A failure of any one row is
/// contained. Nothing here logs an address, a subject or a body.
/// </summary>
public sealed class OutboundDispatcher(
    IOutboundMailStore store,
    IOutboundTierGate gate,
    IOutboundBackendResolver backends,
    ISendLedger ledger,
    OutboundOptions? options = null,
    TimeProvider? clock = null,
    ILogger<OutboundDispatcher>? logger = null)
{
    private readonly OutboundOptions _options = (options ?? new OutboundOptions()).Normalized();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ILogger _logger = logger ?? NullLogger<OutboundDispatcher>.Instance;

    /// <summary>Persists a submission once per key. Null when the sender has no mailbox (nothing is stored, so nothing is sent).</summary>
    public Task<QueuedOutbound?> EnqueueAsync(OutboundMail mail, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mail);
        var now = _clock.GetUtcNow();
        var rfcId = SentCopy.MessageId(mail.Key, mail.From.Domain);
        return store.EnqueueAsync(new OutboundToStore(mail, rfcId, SentCopy.Render(mail, rfcId, now), now), ct);
    }

    /// <summary>
    /// Claims <paramref name="key"/> and sends it. <paramref name="recheckGate"/> asks the tier gate again first (the worker does; the inline
    /// attempt right after the submission, which just asked, does not).
    /// </summary>
    public async Task<OutboundAttemptOutcome> AttemptAsync(string key, bool recheckGate, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        var job = await store.ClaimAsync(key, now, _options.Lease, _options.MaxAttempts, ct).ConfigureAwait(false);
        if (job is null)
        {
            return OutboundAttemptOutcome.NotClaimed;
        }

        if (recheckGate)
        {
            OutboundGateOutcome decision;
            try
            {
                decision = await gate.CheckAsync(job.Mail, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
#pragma warning disable CA1031 // A failing gate holds the message: fail closed, never send.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _logger.GateFailed(ex);
                decision = OutboundGateOutcome.NeedsApproval;
            }

            if (decision == OutboundGateOutcome.Refuse)
            {
                await store.MarkFailedAsync(key, "refused", ct).ConfigureAwait(false);
                _logger.Failed(job.MessageId, "refused");
                return OutboundAttemptOutcome.Failed;
            }

            if (decision != OutboundGateOutcome.Allow)
            {
                return await HoldAsync(key, "needs_approval", ct).ConfigureAwait(false);
            }
        }

        var backend = backends.Resolve(job.Mail.From);
        if (backend is null)
        {
            return await HoldAsync(key, "no_backend", ct).ConfigureAwait(false);
        }

        SendReceipt receipt;
        try
        {
            receipt = await ledger.SendOnceAsync(key, token => backend.SendAsync(job.Mail, token), ct).ConfigureAwait(false);
        }
        catch (MailSendHeldException)
        {
            return await HoldAsync(key, "send_held", ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // One failed send is recorded and retried; it must not stop the pass.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.SendFailed(ex, job.MessageId, job.Attempt);
            if (job.Attempt >= _options.MaxAttempts)
            {
                await store.MarkFailedAsync(key, "send_failed", ct).ConfigureAwait(false);
                _logger.Failed(job.MessageId, "send_failed");
                return OutboundAttemptOutcome.Failed;
            }

            await store.MarkRetryAsync(key, _clock.GetUtcNow() + _options.Backoff(job.Attempt), "send_failed", refundAttempt: false, ct).ConfigureAwait(false);
            return OutboundAttemptOutcome.Retry;
        }

        // The back end has the message. If recording that fails the row stays in flight and, within this process, the ledger answers the next
        // claim with the same receipt instead of sending again.
        await store.MarkSentAsync(key, receipt.BackendMessageId, _clock.GetUtcNow(), ct).ConfigureAwait(false);
        return OutboundAttemptOutcome.Sent;
    }

    /// <summary>One worker pass: give up what has no attempts left, then try the due rows, at most the batch limit, each failing soft.</summary>
    public async Task<OutboundSweepResult> SweepAsync(CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        var exhausted = await store.FailExhaustedAsync(_options.MaxAttempts, now, ct).ConfigureAwait(false);
        if (exhausted > 0)
        {
            _logger.Exhausted(exhausted);
        }

        var keys = await store.DueKeysAsync(now, _options.BatchLimit, ct).ConfigureAwait(false);
        int attempted = 0, sent = 0, failed = exhausted, errors = 0;
        foreach (var key in keys)
        {
            try
            {
                switch (await AttemptAsync(key, recheckGate: true, ct).ConfigureAwait(false))
                {
                    case OutboundAttemptOutcome.NotClaimed:
                        break;
                    case OutboundAttemptOutcome.Sent:
                        attempted++;
                        sent++;
                        break;
                    case OutboundAttemptOutcome.Failed:
                        attempted++;
                        failed++;
                        break;
                    default:
                        attempted++;
                        break;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
#pragma warning disable CA1031 // One row's store failure must not stop the others; the next pass finds it again.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                errors++;
                _logger.RowFailed(ex);
            }
        }

        var backlog = await store.CountAsync(ct).ConfigureAwait(false);
        return new OutboundSweepResult(attempted, sent, failed, errors, backlog);
    }

    private async Task<OutboundAttemptOutcome> HoldAsync(string key, string reason, CancellationToken ct)
    {
        // A hold gives the attempt back: waiting for an approval or a back end is not a failed send and must not use the cap up.
        await store.MarkRetryAsync(key, _clock.GetUtcNow() + _options.Backoff(1), reason, refundAttempt: true, ct).ConfigureAwait(false);
        return OutboundAttemptOutcome.Held;
    }
}

/// <summary>The Sent copy of a submission: a plain RFC 5322 message built from what the submitter composed, with a Message-ID derived from the key.</summary>
internal static class SentCopy
{
    /// <summary>A stable Message-ID for a key, so a repeated key never makes a second message.</summary>
    public static string MessageId(string key, string domain)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32];
        var host = new string([.. domain.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-')]);
        return $"<{hash}@{(host.Length == 0 ? "invalid" : host)}>";
    }

    /// <summary>Renders the copy. Control characters in a header value become spaces; the text part is UTF-8 and base64 encoded.</summary>
    public static byte[] Render(OutboundMail mail, string messageId, DateTimeOffset date)
    {
        var text = new StringBuilder();
        text.Append("From: ").Append(Header(mail.From.Address)).Append("\r\n");
        text.Append("To: ").Append(string.Join(", ", mail.To.Select(Header))).Append("\r\n");
        text.Append("Subject: ").Append(Subject(mail.Subject)).Append("\r\n");
        text.Append("Date: ").Append(date.UtcDateTime.ToString("ddd, dd MMM yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)).Append(" +0000\r\n");
        text.Append("Message-ID: ").Append(messageId).Append("\r\n");
        text.Append("MIME-Version: 1.0\r\n");
        text.Append("Content-Type: text/plain; charset=utf-8\r\n");
        text.Append("Content-Transfer-Encoding: base64\r\n\r\n");
        var body = Convert.ToBase64String(Encoding.UTF8.GetBytes(mail.TextBody ?? string.Empty));
        for (var i = 0; i < body.Length; i += 76)
        {
            text.Append(body, i, Math.Min(76, body.Length - i)).Append("\r\n");
        }

        return Encoding.ASCII.GetBytes(text.ToString());
    }

    private static string Header(string value) => new([.. (value ?? string.Empty).Select(c => c < ' ' || c == '\u007f' || c > '~' ? ' ' : c)]);

    private static string Subject(string subject)
    {
        var clean = new string([.. (subject ?? string.Empty).Select(c => char.IsControl(c) ? ' ' : c)]);
        if (clean.All(char.IsAscii))
        {
            return clean;
        }

        // RFC 2047 encoded words of at most 45 bytes each (75 characters with the framing), split on text element boundaries.
        var words = new List<string>();
        var chunk = new StringBuilder();
        var bytes = 0;
        foreach (var rune in clean.EnumerateRunes())
        {
            var size = rune.Utf8SequenceLength;
            if (bytes + size > 45)
            {
                words.Add(Word(chunk.ToString()));
                chunk.Clear();
                bytes = 0;
            }

            chunk.Append(rune);
            bytes += size;
        }

        if (chunk.Length > 0)
        {
            words.Add(Word(chunk.ToString()));
        }

        return string.Join("\r\n ", words);
    }

    private static string Word(string text) => "=?utf-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(text)) + "?=";
}
