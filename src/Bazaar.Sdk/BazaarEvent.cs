using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;

namespace Bazaar.Sdk;

/// <summary>A server-originated event. The payload stays encoded until <see cref="Decode{T}"/>, so an event type this SDK does not know costs nothing.</summary>
public sealed class BazaarEvent
{
    private readonly Envelope _envelope;
    private readonly IWireCodec _codec;

    internal BazaarEvent(Envelope envelope, IWireCodec codec)
    {
        _envelope = envelope;
        _codec = codec;
    }

    /// <summary>Message type, such as <c>gc.message</c> (see <see cref="WireTypes"/>).</summary>
    public string Type => _envelope.T;

    /// <summary>Stream name, such as <c>gc:&lt;id&gt;</c>, or null.</summary>
    public string? Stream => _envelope.S;

    /// <summary>Sequence on a GC stream, or null.</summary>
    public long? Sequence => _envelope.N;

    /// <summary>Server time of the event, or null.</summary>
    public DateTimeOffset? ServerTime => _envelope.Ts;

    /// <summary>Decodes the payload as <typeparamref name="T"/>.</summary>
    /// <exception cref="WireFormatException">The payload is missing or does not match.</exception>
    public T Decode<T>() => _codec.DecodePayload<T>(_envelope);

    /// <summary>The payload as a GC message when this is a <c>gc.message</c> event; otherwise null.</summary>
    public WireGcMessage? AsGcMessage() => Type == WireTypes.GcMessage ? Decode<WireGcMessage>() : null;
}
