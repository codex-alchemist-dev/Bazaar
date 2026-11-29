using Bazaar.Contracts.Graph;

namespace Bazaar.Server.Constellation.Tiles;

/// <summary>An HTTP-shaped result for one tile request: status, content type and body.</summary>
public sealed record TileResponse(int StatusCode, string ContentType, byte[] Body);

/// <summary>
/// The Constellation tile endpoint's handler (doc 19). The HTTP surface depends on this, not on the module's implementation.
/// </summary>
public interface IConstellationTileHandler
{
    /// <summary>Answers one viewport request. Never throws for a bad request: it returns the HTTP-shaped error instead.</summary>
    Task<TileResponse> HandleAsync(ViewportRequest request, CancellationToken cancellationToken = default);
}
