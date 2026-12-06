using Bazaar.Degradation;

namespace Bazaar.Server.Security.KillSwitch;

/// <summary>Names an agent safety store that has no database behind it and reports it to health. Resolution-time, never throws.</summary>
public static class SafetyStoreDegradation
{
    /// <summary>What the durable stores need: a database, through the Postgres provider that owns the store.</summary>
    public const string DurableStoreNeed = "a database (NpgsqlDataSource) and the agent-safety Postgres provider";

    /// <summary>Builds the degraded part for <paramref name="part"/> and reports it when a health sink is registered.</summary>
    public static DegradedPart Report(IServiceProvider sp, string part)
    {
        ArgumentNullException.ThrowIfNull(sp);
        DegradedPart degraded = new("agent-safety", part, [DurableStoreNeed]);
        (sp.GetService(typeof(IDegradedParts)) as IDegradedParts)?.Report(degraded.Module, degraded.Part, degraded.Missing);
        return degraded;
    }
}

/// <summary>
/// <see cref="INonceStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback in a default install). No nonce
/// can be recorded, so none can be accepted: <see cref="AddAsync"/> throws <see cref="PartUnavailableException"/> (no release
/// challenge is issued) and <see cref="TryConsumeAsync"/> always answers "never issued", so an owner-signed payload is rejected and a
/// replay is impossible.
/// </summary>
public sealed class UnavailableNonceStore(DegradedPart part) : INonceStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task AddAsync(PendingNonce nonce, CancellationToken ct = default) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<PendingNonce?> TryConsumeAsync(byte[] nonce, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(nonce);
        return Task.FromResult<PendingNonce?>(null);
    }
}

/// <summary>
/// <see cref="IKillSwitchStateStore"/> for a host with no database. The stops cannot be loaded, so <see cref="LoadAsync"/> throws
/// <see cref="PartUnavailableException"/>; <see cref="KillSwitchEngine"/> reads a failed load as "not loaded" and denies every effect
/// (agents stopped, health Failing), so a restart with no database never silently lifts a stop. Writes throw too: nothing is kept
/// and nothing is lifted.
/// </summary>
public sealed class UnavailableKillSwitchStateStore(DegradedPart part) : IKillSwitchStateStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<KillSwitchStatus> LoadAsync(CancellationToken ct = default) => Task.FromException<KillSwitchStatus>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task SetGlobalAsync(KillSwitchStop engaged, CancellationToken ct = default) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task ClearGlobalAsync(CancellationToken ct = default) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task SetAgentStopAsync(KillSwitchStop engaged, CancellationToken ct = default) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task ClearAgentStopAsync(string agentId, CancellationToken ct = default) => Task.FromException(new PartUnavailableException(Part));
}

/// <summary>
/// <see cref="IContainmentStateStore"/> for a host with no database. Which agents are contained cannot be known, so every read throws
/// <see cref="PartUnavailableException"/> and a reader never reports an agent as free (the VM start check keeps the VM down); a write
/// throws, so a release can never remove an agent. The module pairs this store with a containment that still pauses and revokes on
/// a contain.
/// </summary>
public sealed class UnavailableContainmentStateStore(DegradedPart part) : IContainmentStateStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<IReadOnlyList<ContainedAgent>> LoadAsync(CancellationToken ct = default) =>
        Task.FromException<IReadOnlyList<ContainedAgent>>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task AddAsync(ContainedAgent agent, CancellationToken ct = default) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task RemoveAsync(string agentId, CancellationToken ct = default) => Task.FromException(new PartUnavailableException(Part));
}
