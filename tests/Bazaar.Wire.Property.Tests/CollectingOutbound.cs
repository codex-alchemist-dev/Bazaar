using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Wire.Sync;

namespace Bazaar.WireProperties;

/// <summary>The socket side of one simulated connection: every frame the server queues, in order, decoded when it is a GC message.</summary>
internal sealed class CollectingOutbound : IConnectionOutbound
{
    private static readonly JsonWireCodec _codec = new();
    private readonly Lock _gate = new();
    private readonly List<Envelope> _frames = [];

    public bool TryEnqueue(in Envelope envelope)
    {
        lock (_gate) _frames.Add(envelope);
        return true;
    }

    public ValueTask EnqueueAsync(Envelope envelope, CancellationToken ct)
    {
        lock (_gate) _frames.Add(envelope);
        return ValueTask.CompletedTask;
    }

    public void EnqueueControl(Envelope envelope)
    {
        lock (_gate) _frames.Add(envelope);
    }

    public IReadOnlyList<Envelope> Frames
    {
        get { lock (_gate) return [.. _frames]; }
    }

    public IReadOnlyList<WireGcMessage> Messages
    {
        get { lock (_gate) return [.. _frames.Where(f => f.T == WireTypes.GcMessage).Select(f => _codec.DecodePayload<WireGcMessage>(f))]; }
    }

    public int LaggedCount
    {
        get { lock (_gate) return _frames.Count(f => f.T == WireTypes.Lagged); }
    }

    public static JsonWireCodec Codec => _codec;
}
