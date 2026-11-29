using Bazaar.Server.Vms.Environments;

namespace Bazaar.Server.Vms.Lifecycle;

/// <summary>What one run of <see cref="VmBackendBackfill"/> did. <see cref="Backend"/> is null when no backend was configured and nothing was written.</summary>
public sealed record VmBackendBackfillReport(
    string? Backend,
    int ImagesBackfilled,
    int VmsBackfilled,
    int ImagesWithoutBackend,
    int VmsWithoutBackend);

/// <summary>
/// Sets the backend key on rows written before the router (migration 0002 left them NULL). Those rows were all made by the old Host, which
/// ran one backend: the first configured one in the order Hyper-V, KVM, Windows Sandbox. The backfill names that backend once, and only
/// NULL rows change, so a second run is a no-op. With no backend configured it writes nothing and the NULL rows keep failing closed.
/// </summary>
public sealed class VmBackendBackfill(IEnvironmentRepository repository)
{
    /// <summary>The backend keys in the order the old Host picked them: Hyper-V first, then KVM, then Windows Sandbox.</summary>
    public static readonly IReadOnlyList<string> LegacyOrder = [VmBackendKeys.HyperV, VmBackendKeys.Kvm, VmBackendKeys.WindowsSandbox];

    /// <summary>The backend the old Host would have picked from <paramref name="configuredKeys"/>, or null when none is configured.</summary>
    public static string? LegacyBackendKey(IEnumerable<string> configuredKeys)
    {
        ArgumentNullException.ThrowIfNull(configuredKeys);
        var configured = configuredKeys.ToHashSet(StringComparer.Ordinal);
        return LegacyOrder.FirstOrDefault(configured.Contains);
    }

    /// <summary>Writes <paramref name="legacyKey"/> to every NULL backend row, or writes nothing when it is null.</summary>
    public async Task<VmBackendBackfillReport> RunAsync(string? legacyKey, CancellationToken ct = default)
    {
        if (legacyKey is null)
        {
            return new VmBackendBackfillReport(
                null,
                0,
                0,
                await repository.CountGoldenImagesWithoutBackendAsync(ct).ConfigureAwait(false),
                await repository.CountVmsWithoutBackendAsync(ct).ConfigureAwait(false));
        }

        if (!LegacyOrder.Contains(legacyKey, StringComparer.Ordinal))
        {
            throw new ArgumentException($"'{legacyKey}' is not a legacy VM backend key.", nameof(legacyKey));
        }

        var images = await repository.BackfillGoldenImageBackendAsync(legacyKey, ct).ConfigureAwait(false);
        var vms = await repository.BackfillVmBackendAsync(legacyKey, ct).ConfigureAwait(false);
        return new VmBackendBackfillReport(
            legacyKey,
            images,
            vms,
            await repository.CountGoldenImagesWithoutBackendAsync(ct).ConfigureAwait(false),
            await repository.CountVmsWithoutBackendAsync(ct).ConfigureAwait(false));
    }
}
