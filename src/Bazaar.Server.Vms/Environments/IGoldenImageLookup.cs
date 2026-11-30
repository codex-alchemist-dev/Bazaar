namespace Bazaar.Server.Vms.Environments;

/// <summary>The golden image read that provisioning needs. <see cref="IEnvironmentRepository"/> extends it.</summary>
public interface IGoldenImageLookup
{
    /// <summary>The newest golden image of <paramref name="os"/> that is Ready (highest version), or null when there is none.</summary>
    Task<GoldenImageRecord?> GetNewestReadyGoldenImageAsync(VmOs os, CancellationToken ct = default);

    /// <summary>Reads one golden image by id, in any state, or null when no image has that id.</summary>
    Task<GoldenImageRecord?> GetGoldenImageAsync(Guid id, CancellationToken ct = default);

    /// <summary>Counts the VMs that are not retired and were cut from this golden image.</summary>
    Task<int> CountLiveChildrenAsync(Guid imageId, CancellationToken ct = default);
}
