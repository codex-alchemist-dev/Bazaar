namespace Bazaar.Client.Abstractions;

/// <summary>
/// Which hue of the shared hue family a member (agent or human) takes, so every place that colours a person uses the same one: the
/// avatar ring and message-group stroke in the chat, the avatar in the GC rail and the stripe on their board cards (doc 101 section 1.1;
/// doc 93 Colour: "a pane and the Constellation render the same hue for the same item"). The Constellation's own renderer colours stars by
/// cluster, not by member, so it has no member rule to follow yet; this is the client's rule until it has one.
/// Pure and stable across runs, processes and platforms: the 32-bit FNV-1a hash of the id's 16 bytes in RFC 4122 (big-endian) order, mixed
/// by the MurmurHash3 finaliser (so ids that differ in one byte, such as sequential ones, spread), then scaled onto the 12 explicit hue
/// tokens <c>color.hue.0</c> to <c>color.hue.11</c> by its high bits (<c>hash * 12 &gt;&gt; 32</c>). Any client that can read the id's text
/// form gets the same index.
/// </summary>
public static class MemberHue
{
    /// <summary>The number of explicit hue tokens a member's index wraps at.</summary>
    public const int Count = 12;

    private const uint _fnvOffset = 2166136261;
    private const uint _fnvPrime = 16777619;

    /// <summary>The member's hue index, 0 to <see cref="Count"/> minus 1.</summary>
    /// <param name="memberId">The member's principal id.</param>
    public static int IndexOf(Guid memberId)
    {
        Span<byte> bytes = stackalloc byte[16];
        memberId.TryWriteBytes(bytes, bigEndian: true, out _);
        uint hash = _fnvOffset;
        foreach (byte b in bytes)
        {
            hash ^= b;
            hash *= _fnvPrime;
        }

        hash ^= hash >> 16;
        hash *= 0x85EBCA6B;
        hash ^= hash >> 13;
        hash *= 0xC2B2AE35;
        hash ^= hash >> 16;
        return (int)(((ulong)hash * Count) >> 32);
    }
}
