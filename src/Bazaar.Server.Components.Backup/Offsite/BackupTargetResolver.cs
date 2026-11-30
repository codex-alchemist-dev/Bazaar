using Cdax.Backup;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Components.Backup.Offsite;

/// <summary>Chooses the <see cref="IBackupTarget"/> for one upload from the current policy.</summary>
public interface IBackupTargetResolver
{
    /// <summary>Reads the policy now and returns the target. Throws when a configured target cannot be built.</summary>
    Task<IBackupTarget> ResolveAsync(CancellationToken ct);
}

/// <summary>
/// Builds the offsite target per upload (doc 33, "Offsite composition [PROPOSED]"). The component handles <c>none</c> (a
/// <see cref="NoOpBackupTarget"/>) and <c>custom</c> (the keyed operator target) itself. Every other kind is served by the
/// installed <see cref="IBackupTargetProvider"/> whose <see cref="IBackupTargetProvider.Kind"/> matches. The backup component
/// never names a provider SDK, so an uninstalled provider only makes its kind unavailable.
/// </summary>
public sealed class BackupTargetResolver(
    IBackupOffsiteOptions options,
    IOffsiteCredentialSource credentials,
    IEnumerable<IBackupTargetProvider> providers,
    IServiceProvider services,
    TimeProvider time) : IBackupTargetResolver
{
    /// <summary>Service key of the operator's own target for <see cref="OffsiteTargetKind.Custom"/>.</summary>
    public const string CustomTargetKey = "custom";

    public async Task<IBackupTarget> ResolveAsync(CancellationToken ct)
    {
        var current = BackupTargetLocation.Apply(await options.GetAsync(ct).ConfigureAwait(false));
        switch (current.Target)
        {
            case OffsiteTargetKind.None:
                return new NoOpBackupTarget(time);

            case OffsiteTargetKind.Custom:
                return services.GetKeyedService<IBackupTarget>(CustomTargetKey)
                    ?? throw new InvalidOperationException("backup.offsite_target is custom but no IBackupTarget is registered with the key 'custom'.");

            default:
                var provider = providers.FirstOrDefault(p => p.Kind == current.Target)
                    ?? throw new InvalidOperationException($"backup.offsite_target is {current.Target} but no provider module for it is installed.");
                return await provider.CreateAsync(current, credentials, ct).ConfigureAwait(false);
        }
    }
}
