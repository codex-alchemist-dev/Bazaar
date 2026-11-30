using Bazaar.Wire.Abstractions;

namespace Bazaar.Server.Wire.Connection;

/// <summary>
/// The connection layer's side of the transport hand-off (doc 90 section 9): every transport module, WebSocket included, gives its
/// accepted connection to this class, and <see cref="WireConnectionManager"/> runs the wire protocol on it.
/// </summary>
internal sealed class WireConnectionHandoff(WireConnectionManager manager) : IWireConnectionHandoff
{
    public ValueTask HandleAsync(Bazaar.Wire.Abstractions.IWireConnection connection, WireAuthResult authentication, CancellationToken cancellationToken) =>
        new(manager.RunAsync(connection, authentication, null, cancellationToken));

    public ValueTask HandleUnauthenticatedAsync(Bazaar.Wire.Abstractions.IWireConnection connection, string? headerCredential, CancellationToken cancellationToken) =>
        new(manager.RunAsync(connection, null, headerCredential, cancellationToken));
}
