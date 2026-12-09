using Bazaar.Contracts.Wire.Codec;

namespace Bazaar.Wire.Codec.MessagePack;

/// <summary>Decode caps handed to the generated readers (doc 90 section 4.5).</summary>
internal sealed class MsgPackLimits
{
    public MsgPackLimits(WireDecodeLimits limits)
    {
        MaxDepth = limits.MaxDepth;
        MaxStringBytes = limits.MaxStringBytes;
        MaxItems = limits.MaxCollectionItems;
    }

    private MsgPackLimits(MsgPackLimits source)
    {
        MaxDepth = source.MaxDepth;
        MaxStringBytes = source.MaxStringBytes;
        MaxItems = source.MaxItems;
    }

    public int MaxDepth { get; }

    /// <summary>The current container nesting of one decode. MessagePack-CSharp 4.0's reader has no depth counter, so it is tracked here; use <see cref="Begin"/> for a fresh one per decode.</summary>
    public int Depth { get; set; }

    /// <summary>Returns a copy with depth zero, for one decode call (instances are not shared across threads).</summary>
    public MsgPackLimits Begin() => new(this);

    public int MaxStringBytes { get; }

    public int MaxItems { get; }
}
