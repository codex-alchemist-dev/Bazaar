using Bazaar.Server.Wire.Discovery;

namespace Bazaar.Server.Wire.Connection;

/// <summary>
/// The floor this module serves: transport <c>ws</c> and codec <c>json</c> (doc 90 sections 1, 2 and 6). Both are on whenever the
/// module is composed, and no setting removes them. The module owns the WebSocket listener and the JSON codec, so it advertises them.
/// </summary>
internal sealed class WireConnectionDiscoveryContribution : IWireDiscoveryContribution
{
    public IReadOnlyList<string> Transports { get; } = ["ws"];

    public IReadOnlyList<string> Codecs { get; } = ["json"];
}
