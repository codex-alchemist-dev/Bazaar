using Bazaar.Wire.Abstractions;

namespace Bazaar.Client.Abstractions.Wire;

/// <summary>Adapts a <c>Bazaar.Wire.Abstractions</c> connection to the client's connection type, keeping its transport and codec.</summary>
internal sealed class ProfiledConnection(Bazaar.Wire.Abstractions.IWireConnection inner) : IProfiledWireConnection
{
    public string Transport => inner.Profile.Transport;

    public string Codec => inner.Profile.Codec;

    public ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken) => inner.SendAsync(frame, cancellationToken);

    public async ValueTask<WireReceive> ReceiveAsync(CancellationToken cancellationToken)
    {
        var received = await inner.ReceiveAsync(cancellationToken).ConfigureAwait(false);
        return received.IsClosed ? WireReceive.Closed(received.CloseCode ?? 0) : WireReceive.Data(received.Frame);
    }

    public ValueTask DisposeAsync() => inner.DisposeAsync();
}
