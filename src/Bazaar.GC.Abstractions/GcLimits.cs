namespace Bazaar.Server.Gc;

/// <summary>Limits every GC writer shares, so a poster outside the GC module applies the same bound.</summary>
public static class GcLimits
{
    /// <summary>
    /// The ceiling of <c>gc.message_max_bytes</c>, in UTF-8 bytes: the most a send, an edit or an agent post may carry.
    /// The setting may tighten this, never loosen it (docs/design/01).
    /// </summary>
    public const int MaxMessageBytes = 32768;

    /// <summary>
    /// Longest chunk, in UTF-16 units, that always fits <see cref="MaxMessageBytes"/> (a unit is at most 3 UTF-8 bytes).
    /// For writers that split long text, such as the thinking GC.
    /// </summary>
    public const int MaxChunkChars = MaxMessageBytes / 3;
}

/// <summary>The message size cap in force (<c>gc.message_max_bytes</c>), for writers outside the GC module.</summary>
public interface IGcMessageLimit
{
    /// <summary>The cap in UTF-8 bytes, never above <see cref="GcLimits.MaxMessageBytes"/>.</summary>
    ValueTask<int> MaxBytesAsync(CancellationToken ct);
}
