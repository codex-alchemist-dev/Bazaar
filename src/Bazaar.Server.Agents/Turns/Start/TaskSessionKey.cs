using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Server.Agents.Turns.Start;

/// <summary>
/// The session id of a card (doc 06, "Session key"). The turns of one agent on one card share a session, so hard taint set in one
/// turn still gates the next. The id is derived from the agent id and the card id, so it is the same on every wake and after a restart,
/// differs for every card, and differs for every agent on the same card: taint never crosses to another card, another agent or a
/// wake that names no card.
/// </summary>
public static class TaskSessionKey
{
    /// <summary>The stable session id for this agent on this card.</summary>
    public static Guid For(Guid agentId, Guid taskId)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes($"bazaar.task-session:{agentId:D}:{taskId:D}"), hash);
        Span<byte> bytes = hash[..16];
        // Version 8 (custom) and the RFC 4122 variant, so the id reads as a well-formed UUID.
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}
