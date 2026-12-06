using System.Buffers;
using System.Text;
using System.Text.Json;
using Cdax.Tabula;

namespace Bazaar.Server.DevSandbox;

/// <summary>
/// In-memory, append-only, hash-chained audit trail for one sandbox run (doc 48 section 2.1 rule 7). Each event carries the
/// SHA-256 of the previous event; the first event links to 64 zeros. Appends are serialised with a lock, so concurrent writers
/// still produce one valid chain. Read-back is checked with <see cref="VerifyEvents(IReadOnlyList{SandboxAuditEvent})"/>.
/// Hashing and verification are done by Cdax.Tabula on the named chain <c>devsandbox.run</c>, one Tabula entry per event
/// (sequence is <see cref="SandboxAuditEvent.Sequence"/> plus one). This is an in-memory per-run trace, so it keeps its own
/// Tabula chain id rather than the main audit_log chain.
/// </summary>
public sealed class HashChainedAuditTrail : ISandboxAuditTrail
{
    /// <summary>The previous-hash value of the first event, and the head hash of an empty trail.</summary>
    private const string _genesisHash = "0000000000000000000000000000000000000000000000000000000000000000";

    /// <summary>The Tabula chain every sandbox run writes to. Each run has its own in-memory trail, so this is its own chain.</summary>
    private static readonly ChainId _chain = new("devsandbox.run");

    /// <summary>The Tabula operation kind of every sandbox audit event (<c>module.noun.verb</c>).</summary>
    private const string _kind = "devsandbox.action.decided";

    /// <summary>The canonical principal text written as the actor of every event. The sandbox runner is a host-run service.</summary>
    private static readonly Cdax.Core.PrincipalAction _actor = new(Cdax.Core.Principal.System("devsandbox"));

    private readonly object _lock = new();
    private readonly List<SandboxAuditEvent> _events = [];
    private readonly TimeProvider _time;
    private ChainEntry? _head;

    /// <summary>Creates an empty trail.</summary>
    /// <param name="time">The clock used for event timestamps. Defaults to <see cref="TimeProvider.System"/>.</param>
    public HashChainedAuditTrail(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public IReadOnlyList<SandboxAuditEvent> Events
    {
        get
        {
            lock (_lock)
            {
                return _events.ToArray();
            }
        }
    }

    /// <inheritdoc />
    public string HeadHash
    {
        get
        {
            lock (_lock)
            {
                return _events.Count == 0 ? _genesisHash : _events[^1].Hash;
            }
        }
    }

    /// <inheritdoc />
    public SandboxAuditEvent Append(SandboxAction action, SandboxDecision decision, string reason)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(reason);

        lock (_lock)
        {
            var sequence = _events.Count;
            var at = _time.GetUtcNow();
            var entry = ChainHasher.Append(_chain, _head, at, _actor, _kind, CanonicalPayload(action, decision, reason));
            var appended = new SandboxAuditEvent(sequence, at, action, decision, reason, ToHex(entry.PrevHash), ToHex(entry.Hash));
            _events.Add(appended);
            _head = entry;
            return appended;
        }
    }

    /// <inheritdoc />
    public bool Verify()
    {
        lock (_lock)
        {
            return VerifyEvents(_events);
        }
    }

    /// <summary>
    /// Checks a list of events read back from storage: sequence numbers run 0, 1, 2 with no gaps, each event links to the
    /// previous event's hash (64 zeros for the first), and each stored hash matches a recomputation over its fields. The check is
    /// Cdax.Tabula's chain verification. Any mismatch returns false; an empty list is valid.
    /// </summary>
    /// <param name="events">The events in stored order.</param>
    /// <returns>True when the whole chain verifies.</returns>
    public static bool VerifyEvents(IReadOnlyList<SandboxAuditEvent> events) => VerifyEvents(events, null);

    /// <summary>
    /// Like <see cref="VerifyEvents(IReadOnlyList{SandboxAuditEvent})"/>, and when <paramref name="expectedHeadHash"/> is given (the
    /// head hash stored outside the stream, for example in the run result) the last event's hash must equal it. A chain alone cannot
    /// show that events were cut off its end or that a whole shorter valid chain was swapped in; only the stored head can.
    /// </summary>
    /// <param name="events">The events in stored order.</param>
    /// <param name="expectedHeadHash">The head hash stored with the run result (64 zeros for an empty stream), or null to skip the check.</param>
    /// <returns>True when the chain verifies and, when given, ends at the expected head.</returns>
    public static bool VerifyEvents(IReadOnlyList<SandboxAuditEvent> events, string? expectedHeadHash)
    {
        ArgumentNullException.ThrowIfNull(events);

        byte[]? expectedHead = null;
        if (expectedHeadHash is not null)
        {
            expectedHead = FromHex(expectedHeadHash);
            if (expectedHead is null)
            {
                return false;
            }
        }

        var entries = new List<ChainEntry>(events.Count);
        foreach (var e in events)
        {
            if (e is null || e.Action is null || e.Action.Class is null || e.Action.Target is null || e.Action.Payload is null
                || e.Reason is null || e.PreviousHash is null || e.Hash is null)
            {
                return false;
            }

            var previous = FromHex(e.PreviousHash);
            var hash = FromHex(e.Hash);
            if (previous is null || hash is null)
            {
                return false;
            }

            entries.Add(new ChainEntry(
                _chain,
                e.Sequence + 1,
                e.At,
                _actor,
                _kind,
                CanonicalPayload(e.Action, e.Decision, e.Reason),
                previous,
                hash));
        }

        return ChainVerifier.Verify(_chain, entries, expectedHead).IsValid;
    }

    /// <summary>
    /// Computes the lowercase hex hash of one event, as Cdax.Tabula computes it for the <c>devsandbox.run</c> chain. The payload
    /// is the canonical JSON of the action kind, class, target and payload, the decision and the reason. The sequence is
    /// zero-based here and becomes Tabula's one-based sequence.
    /// </summary>
    /// <param name="sequence">Zero-based position in the stream.</param>
    /// <param name="at">When the event was recorded.</param>
    /// <param name="action">The action.</param>
    /// <param name="decision">The policy decision.</param>
    /// <param name="reason">The reason for the decision.</param>
    /// <param name="previousHash">The previous event's hash as 64 lowercase hex characters, or 64 zeros for the first event.</param>
    /// <returns>The hash as 64 lowercase hex characters.</returns>
    /// <exception cref="ArgumentException"><paramref name="previousHash"/> is not 64 lowercase hex characters.</exception>
    public static string ComputeHash(
        long sequence,
        DateTimeOffset at,
        SandboxAction action,
        SandboxDecision decision,
        string reason,
        string previousHash)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentNullException.ThrowIfNull(previousHash);

        var previous = FromHex(previousHash) ?? throw new ArgumentException("Previous hash must be 64 lowercase hex characters.", nameof(previousHash));
        var hash = ChainHasher.ComputeHash(
            _chain,
            sequence + 1,
            at,
            _actor,
            _kind,
            CanonicalPayload(action, decision, reason),
            previous);
        return ToHex(hash);
    }

    /// <summary>
    /// The payload text of one event: a JSON object with sorted keys and no whitespace (class, decision, kind, payload, reason,
    /// target).
    /// </summary>
    private static string CanonicalPayload(SandboxAction action, SandboxDecision decision, string reason)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("class", action.Class);
            writer.WriteString("decision", decision.ToString());
            writer.WriteString("kind", action.Kind.ToString());
            writer.WriteString("payload", action.Payload);
            writer.WriteString("reason", reason);
            writer.WriteString("target", action.Target);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string ToHex(byte[] hash) => Convert.ToHexStringLower(hash);

    /// <summary>Parses 64 lowercase hex characters into 32 bytes. Returns null for any other text.</summary>
    private static byte[]? FromHex(string hex)
    {
        if (hex.Length != ChainHasher.HashLength * 2)
        {
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            return null;
        }

        return ToHex(bytes) == hex ? bytes : null;
    }
}
