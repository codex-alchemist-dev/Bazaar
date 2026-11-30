using Cdax.Settings;

namespace Bazaar.Server.ResourceLedger;

/// <summary>The ledger's operator settings as the engine reads them (doc 74 section 6.6).</summary>
public sealed record LedgerPolicy
{
    /// <summary>The shipped defaults.</summary>
    public static LedgerPolicy Default { get; } = new();

    /// <summary>TTL of a lease that does not name one.</summary>
    public TimeSpan DefaultTtl { get; init; } = TimeSpan.FromSeconds(LedgerSettings.LeaseTtlSeconds.Default);

    /// <summary>How long restart-unconfirmed leases keep holding capacity.</summary>
    public TimeSpan ReconcileGrace { get; init; } = TimeSpan.FromSeconds(LedgerSettings.ReconcileGraceSeconds.Default);

    /// <summary>Most leases one sweep pass may expire.</summary>
    public int MaxExpireBurst { get; init; } = LedgerSettings.MaxExpireBurst.Default;

    /// <summary>Whether a queue request may wait.</summary>
    public bool QueueEnabled { get; init; } = LedgerSettings.QueueEnabled.Default;
}

/// <summary>Where the engine gets its policy. Read on every operation, so a settings change applies without a restart.</summary>
public interface ILedgerPolicySource
{
    /// <summary>The current policy.</summary>
    ValueTask<LedgerPolicy> GetAsync(CancellationToken ct);
}

/// <summary>A policy source that always returns one policy.</summary>
public sealed class FixedLedgerPolicy(LedgerPolicy? policy = null) : ILedgerPolicySource
{
    /// <inheritdoc />
    public ValueTask<LedgerPolicy> GetAsync(CancellationToken ct) => ValueTask.FromResult(policy ?? LedgerPolicy.Default);
}

/// <summary>Reads the policy from the settings store. A setting that cannot be read falls back to its default, which is the safe one.</summary>
public sealed class SettingsLedgerPolicy(ISettingStore settings) : ILedgerPolicySource
{
    /// <inheritdoc />
    public async ValueTask<LedgerPolicy> GetAsync(CancellationToken ct) => new()
    {
        DefaultTtl = TimeSpan.FromSeconds(await ReadAsync(LedgerSettings.LeaseTtlSeconds, ct).ConfigureAwait(false)),
        ReconcileGrace = TimeSpan.FromSeconds(await ReadAsync(LedgerSettings.ReconcileGraceSeconds, ct).ConfigureAwait(false)),
        MaxExpireBurst = await ReadAsync(LedgerSettings.MaxExpireBurst, ct).ConfigureAwait(false),
        QueueEnabled = await ReadAsync(LedgerSettings.QueueEnabled, ct).ConfigureAwait(false),
    };

    private async Task<T> ReadAsync<T>(SettingKey<T> key, CancellationToken ct)
    {
        try
        {
            return await settings.GetAsync(key, string.Empty, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidSettingValueException or InvalidOperationException)
        {
            return key.Default;
        }
    }
}
