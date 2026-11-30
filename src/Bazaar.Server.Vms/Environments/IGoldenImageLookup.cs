namespace Bazaar.Server.Vms.Environments;

/// <summary>The golden image read that provisioning needs. <see cref="IEnvironmentRepository"/> extends it.</summary>
public interface IGoldenImageLookup
{
    /// <summary>The newest golden image of <paramref name="os"/> that is Ready (highest version), or null when there is none.</summary>
    Task<GoldenImageRecord?> GetNewestReadyGoldenImageAsync(VmOs os, CancellationToken ct = default);
}
