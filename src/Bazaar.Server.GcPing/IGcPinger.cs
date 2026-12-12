using Bazaar.Server.Agents.Turns.Posting;

namespace Bazaar.Server.GcPing;

/// <summary>One piece of a visible ping: plain text, or a mention of one principal.</summary>
public abstract record PingPart
{
    /// <summary>Plain text.</summary>
    public static PingPart Text(string text) => new TextPart(text);

    /// <summary>
    /// A mention of <paramref name="principalId"/>. It renders as <c>@handle</c> when the principal is an active member of the GC and
    /// has a handle, and as <paramref name="fallbackName"/> (plain text, no wake) otherwise.
    /// </summary>
    public static PingPart Mention(Guid principalId, string fallbackName) => new MentionPart(principalId, fallbackName);
}

/// <summary>Plain text part.</summary>
public sealed record TextPart(string Value) : PingPart;

/// <summary>Mention part.</summary>
public sealed record MentionPart(Guid PrincipalId, string FallbackName) : PingPart;

/// <summary>What a ping did.</summary>
/// <param name="Posted">True when the message is in the GC (a repeat of an earlier key counts, <paramref name="Duplicate"/> says so).</param>
/// <param name="Duplicate">True when the key had been used and nothing new was written.</param>
/// <param name="Seq">The message's seq, when it is in the GC.</param>
/// <param name="Mentioned">Principals that were mentioned and got a mention row.</param>
/// <param name="NotMentioned">Principals the text named that were not active members, so they got plain text and no wake.</param>
public sealed record PingResult(bool Posted, bool Duplicate, long? Seq, IReadOnlyList<Guid> Mentioned, IReadOnlyList<Guid> NotMentioned);

/// <summary>
/// Posts a message into a GC that pings other members (docs/design/06, "Visible pings" [PROPOSED]). Owner ruling 2026-12-12: agents
/// communicate by chat (ping, message, attach), never through a hidden queue. The message is authored by the system principal.
/// </summary>
public interface IGcPinger
{
    /// <summary>The GC's active members with their handles, as a mention would see them.</summary>
    Task<GcMentionRoster> MembersAsync(Guid gcId, CancellationToken ct);

    /// <summary>
    /// Posts one message made of <paramref name="parts"/>. Mentions of active members become mention rows, so those agents wake as for
    /// any @mention. <paramref name="key"/> is the idempotency key (unique per GC for this author): a repeat writes nothing.
    /// <paramref name="sealAsAgentId"/> names the agent whose key seals the body.
    /// </summary>
    Task<PingResult> PostAsync(Guid gcId, Guid sealAsAgentId, string key, IReadOnlyList<PingPart> parts, CancellationToken ct);

    /// <summary>
    /// Adds <paramref name="principalId"/> to the GC as a member with a system event (<c>member_added</c>) in the log, so everyone in the chat sees who joined.
    /// <paramref name="key"/> is the idempotency key. False when the GC is archived or missing; a repeat counts as joined.
    /// </summary>
    Task<bool> JoinAsync(Guid gcId, Guid principalId, string key, CancellationToken ct);
}
