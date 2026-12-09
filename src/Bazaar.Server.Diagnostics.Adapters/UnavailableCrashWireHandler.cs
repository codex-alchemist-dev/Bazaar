using Bazaar.Contracts.Wire;
using Bazaar.Degradation;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.Server.Diagnostics.Adapters;

/// <summary>
/// Stands in for a crash wire handler whose stores are not composed. The request type answers "unsupported", as if the part
/// were not installed (docs/design/BAZAAR-COMPONENTS.md section 4.3).
/// </summary>
public sealed class UnavailableCrashWireHandler(string type, DegradedPart part) : IWireRequestHandler
{
    /// <inheritdoc />
    public string Type { get; } = type;

    /// <inheritdoc />
    public ValueTask<WireReply> HandleAsync(WireRequestContext context, CancellationToken cancellationToken) =>
        ValueTask.FromResult(WireReply.Fail(WireErrorCodes.Unsupported, part.Reason));
}
