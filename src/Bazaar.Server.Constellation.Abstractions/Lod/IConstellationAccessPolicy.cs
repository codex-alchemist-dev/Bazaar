namespace Bazaar.Server.Constellation.Lod;

/// <summary>Decides whether a principal may read one graph on the Constellation. The snapshot itself is not filtered per viewer.</summary>
public interface IConstellationAccessPolicy
{
    ValueTask<bool> CanReadAsync(Guid principalId, Guid graphId, CancellationToken cancellationToken);
}
