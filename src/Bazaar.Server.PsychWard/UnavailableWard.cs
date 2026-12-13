using Bazaar.Server.PsychWard.Abstractions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.PsychWard;

/// <summary>
/// The <see cref="IWardJournal"/> used when the host binds no GC log or principal directory: nothing reaches a group chat, and every
/// call says so in the log. The stay itself is unaffected (the journal runs after the state is saved).
/// </summary>
public sealed partial class UnavailableWardJournal(ILogger? logger = null) : IWardJournal
{
    /// <inheritdoc />
    public Task AdmittedAsync(WardStay stay, CancellationToken cancellationToken) => Note("admitted");

    /// <inheritdoc />
    public Task CheckedInAsync(WardStay stay, CancellationToken cancellationToken) => Note("checked_in");

    /// <inheritdoc />
    public Task DischargedAsync(WardStay stay, CancellationToken cancellationToken) => Note("discharged");

    /// <inheritdoc />
    public Task RefusedAsync(WardStay stay, string capability, string tool, DateTimeOffset at, CancellationToken cancellationToken) => Note("refused");

    /// <inheritdoc />
    public Task VentWrittenAsync(VentDraft vent, CancellationToken cancellationToken) => Note("vent_written");

    /// <inheritdoc />
    public Task VentPublishedAsync(VentDraft vent, CancellationToken cancellationToken) => Note("vent_published");

    private Task Note(string what)
    {
        if (logger is not null)
        {
            LogUnavailable(logger, what);
        }

        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Psych Ward journal unavailable: IGcProvisioner, IGcLogWriter or IWardPrincipalDirectory not bound; no GC entry written for {What}")]
    private static partial void LogUnavailable(ILogger logger, string what);
}

/// <summary>Stay store used when the host binds none: every call refuses with a clear message instead of keeping state in memory.</summary>
public sealed class UnavailableWardStayStore : IWardStayStore
{
    private static InvalidOperationException Unbound() => new("Psych Ward unavailable: IWardStayStore not bound (compose AddBazaarPsychWardPostgres).");

    /// <inheritdoc />
    public Task<WardStay?> GetLatestAsync(Guid agentId, CancellationToken cancellationToken) => throw Unbound();

    /// <inheritdoc />
    public Task SaveAsync(WardStay stay, CancellationToken cancellationToken) => throw Unbound();

    /// <inheritdoc />
    public Task<IReadOnlyList<WardStay>> ListActiveAsync(CancellationToken cancellationToken) => throw Unbound();
}

/// <summary>Vent store used when the host binds none: every call refuses with a clear message.</summary>
public sealed class UnavailableVentStore : IVentStore
{
    private static InvalidOperationException Unbound() => new("Psych Ward unavailable: IVentStore not bound (compose AddBazaarPsychWardPostgres).");

    /// <inheritdoc />
    public Task<VentDraft> GetOrAddAsync(VentDraft candidate, CancellationToken cancellationToken) => throw Unbound();

    /// <inheritdoc />
    public Task<VentDraft?> GetAsync(string failureRef, CancellationToken cancellationToken) => throw Unbound();

    /// <inheritdoc />
    public Task UpdateAsync(VentDraft draft, CancellationToken cancellationToken) => throw Unbound();

    /// <inheritdoc />
    public Task<IReadOnlyList<VentDraft>> ListByStatusAsync(VentStatus status, CancellationToken cancellationToken) => throw Unbound();

    /// <inheritdoc />
    public Task AddOpenFailureAsync(Guid agentId, string failureRef, CancellationToken cancellationToken) => throw Unbound();

    /// <inheritdoc />
    public Task ResolveFailureAsync(string failureRef, CancellationToken cancellationToken) => throw Unbound();

    /// <inheritdoc />
    public Task<bool> HasOpenFailureAsync(Guid agentId, CancellationToken cancellationToken) => throw Unbound();
}

/// <summary>The directory used when the host supplies neither a principal directory nor an owner source. It knows nobody, so no GC entry is written.</summary>
internal sealed class NoWardPrincipalDirectory : IWardPrincipalDirectory
{
    public Task<Bazaar.Contracts.Gc.GcPrincipal?> GetOwnerAsync(CancellationToken cancellationToken) => Task.FromResult<Bazaar.Contracts.Gc.GcPrincipal?>(null);

    public Task<Bazaar.Contracts.Gc.GcPrincipal?> GetAgentAsync(Guid agentId, CancellationToken cancellationToken) => Task.FromResult<Bazaar.Contracts.Gc.GcPrincipal?>(null);
}

/// <summary>The owner source used without a database: no owner is known, so no GC entry is written.</summary>
internal sealed class NoWardOwnerSource : IWardOwnerSource
{
    public Task<Bazaar.Contracts.Gc.GcPrincipal?> GetOwnerAsync(CancellationToken cancellationToken) => Task.FromResult<Bazaar.Contracts.Gc.GcPrincipal?>(null);
}
