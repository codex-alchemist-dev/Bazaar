using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace Bazaar.Server.Mail.Quarantine;

/// <summary>The state of a held message (doc 22, "Quarantine and reporting").</summary>
public enum MailQuarantineState
{
    /// <summary>Held outside all agent context. Release is owner-only.</summary>
    Held,
}

/// <summary>
/// The metadata of one held message: reason codes, sender domain, auth result and time. No body, no subject and no link ever
/// appears here; raw content stays out of agent context (doc 22, inbound step 7).
/// </summary>
/// <param name="Id">The entry id.</param>
/// <param name="Mailbox">The mailbox the message was sent to.</param>
/// <param name="BackendId">The back end's id for the message.</param>
/// <param name="RfcMessageId">The Message-ID header, or null when missing. Duplicate delivery is deduped on it.</param>
/// <param name="SenderDomain">The sender's domain, lowercased, or null when the From header did not parse.</param>
/// <param name="Reasons">Every reason that applied, distinct and in enum order.</param>
/// <param name="AuthResult">A short summary such as <c>spf=fail;dkim=none;dmarc=none</c>.</param>
/// <param name="ReceivedAt">When the back end received the message.</param>
/// <param name="State">The state; always <see cref="MailQuarantineState.Held"/> when written by the pipeline.</param>
public sealed record MailQuarantineEntry(
    Guid Id,
    MailboxRef Mailbox,
    string BackendId,
    string? RfcMessageId,
    string? SenderDomain,
    ImmutableArray<QuarantineReason> Reasons,
    string AuthResult,
    DateTimeOffset ReceivedAt,
    MailQuarantineState State = MailQuarantineState.Held);

/// <summary>Stores quarantine metadata. The Postgres implementation is in <c>Bazaar.Server.Mail.Postgres</c>.</summary>
public interface IMailQuarantineStore
{
    /// <summary>Adds one entry. Returns false, and writes nothing, when the same message (mailbox and Message-ID) is already held.</summary>
    Task<bool> AddAsync(MailQuarantineEntry entry, CancellationToken ct);

    /// <summary>How many messages are held. Agents see this count only.</summary>
    Task<int> CountHeldAsync(CancellationToken ct);

    /// <summary>Held entries, newest first, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<MailQuarantineEntry>> ListHeldAsync(int limit, CancellationToken ct);
}

/// <summary>An in-memory store for tests and single-process tools. The component does not register it: the host composes the Postgres store.</summary>
public sealed class InMemoryMailQuarantineStore : IMailQuarantineStore
{
    private readonly ConcurrentDictionary<Guid, MailQuarantineEntry> _entries = new();
    private readonly ConcurrentDictionary<string, byte> _keys = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task<bool> AddAsync(MailQuarantineEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.RfcMessageId is not null && !_keys.TryAdd(entry.Mailbox.Address + "\n" + entry.RfcMessageId, 0))
        {
            return Task.FromResult(false);
        }

        _entries[entry.Id] = entry;
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task<int> CountHeldAsync(CancellationToken ct) =>
        Task.FromResult(_entries.Values.Count(e => e.State == MailQuarantineState.Held));

    /// <inheritdoc />
    public Task<IReadOnlyList<MailQuarantineEntry>> ListHeldAsync(int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<MailQuarantineEntry>>(
            [.. _entries.Values.Where(e => e.State == MailQuarantineState.Held).OrderByDescending(e => e.ReceivedAt).Take(limit)]);
}
