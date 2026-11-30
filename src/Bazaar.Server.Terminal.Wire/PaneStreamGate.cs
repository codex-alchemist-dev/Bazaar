using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Wire;
using Bazaar.Server.Wire.Sync;

namespace Bazaar.Server.Terminal.Wire;

/// <summary>
/// Owns the <c>pane:</c> stream prefix (docs/design/55, section 6.1). Only the owner may subscribe, and only to a name that is a valid
/// terminal id; every other principal and every malformed name is <c>denied</c>. What the owner may then see or type in a given
/// terminal stays the broker's access policy.
/// </summary>
public sealed class PaneStreamGate : IStreamPrefixGate
{
    /// <inheritdoc />
    public string Prefix => WireStreams.PanePrefix;

    /// <inheritdoc />
    public ValueTask<bool> CanSubscribeAsync(Guid principalId, PrincipalKind principalKind, string stream, CancellationToken ct) =>
        ValueTask.FromResult(principalKind == PrincipalKind.Owner && WireStreams.TryParseTerminal(stream, out _));
}
