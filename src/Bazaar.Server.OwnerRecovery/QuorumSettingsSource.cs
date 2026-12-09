using Bazaar.Server.Components.Backup.Recovery;
using Cdax.Settings;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.OwnerRecovery;

/// <summary>
/// Where the owner recovery quorum values come from (doc 48 sections 7 and 7a, PROPOSED): the registry settings the wizard writes
/// (<c>backup.owner_recovery.*</c>) or, without a settings store, the configuration section. Callers turn the result into a policy with
/// <see cref="QuorumSettings.ToPolicy"/>, which applies the floors.
/// </summary>
public interface IQuorumSettingsSource
{
    /// <summary>Reads the current values. Never throws except on cancellation: a bad or unreadable value keeps the shipped default.</summary>
    ValueTask<QuorumSettings> GetAsync(CancellationToken ct = default);
}

/// <summary>Serves a fixed <see cref="QuorumSettings"/>, bound from configuration. Used when no settings store is registered.</summary>
public sealed class ConfigurationQuorumSettingsSource(QuorumSettings settings) : IQuorumSettingsSource
{
    /// <inheritdoc />
    public ValueTask<QuorumSettings> GetAsync(CancellationToken ct = default) => ValueTask.FromResult(settings);
}

/// <summary>
/// Reads <see cref="OwnerRecoverySettings"/> from the settings store on every call, so a change in the wizard or the settings panel applies
/// to the next recovery or setup. Each key is read on its own: one that fails its validator or cannot be read keeps its shipped value
/// and is logged by name only. The policy floors (k of 1 with several backup owners, lock under 24 hours) still apply when the caller builds
/// the policy.
/// </summary>
public sealed class SettingsStoreQuorumSettingsSource(ISettingStore store, ILogger<SettingsStoreQuorumSettingsSource>? logger = null) : IQuorumSettingsSource
{
    /// <inheritdoc />
    public async ValueTask<QuorumSettings> GetAsync(CancellationToken ct = default)
    {
        var shipped = new QuorumSettings();
        return new QuorumSettings
        {
            BackupOwnerCount = await ReadAsync(OwnerRecoverySettings.BackupOwnerCount, shipped.BackupOwnerCount, ct).ConfigureAwait(false),
            Threshold = await ReadAsync(OwnerRecoverySettings.Threshold, shipped.Threshold, ct).ConfigureAwait(false),
            RecoveryTimeLockHours = await ReadAsync(OwnerRecoverySettings.RecoveryTimeLockHours, shipped.RecoveryTimeLockHours, ct).ConfigureAwait(false),
            SealBundleWithQuorumKey = await ReadAsync(OwnerRecoverySettings.SealBundleWithQuorumKey, shipped.SealBundleWithQuorumKey, ct).ConfigureAwait(false),
        };
    }

    private async ValueTask<T> ReadAsync<T>(SettingKey<T> key, T shipped, CancellationToken ct)
    {
        try
        {
            return await store.GetAsync(key, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (logger is not null)
            {
                QuorumSettingsLog.ReadFailed(logger, key.Name, ex.GetType().Name);
            }

            return shipped;
        }
    }
}

internal static partial class QuorumSettingsLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Owner recovery setting {Key} could not be read ({ErrorType}); the shipped value is used.")]
    public static partial void ReadFailed(ILogger logger, string key, string errorType);
}
