using Bazaar.Degradation;

namespace Bazaar.Server.WebAdmin.Security;

/// <summary>
/// <see cref="IAdminSessionStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback; doc 51 "Durable
/// sessions"). No panel session can be kept, so creating one throws <see cref="PartUnavailableException"/> and every cookie validates
/// to nobody, which the gate answers with 401. Fail closed.
/// </summary>
public sealed class UnavailableAdminSessionStore(DegradedPart part) : IAdminSessionStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<CreatedPanelSession> CreateAsync(AdminIdentity identity, DateTimeOffset now, CancellationToken ct = default) =>
        Task.FromException<CreatedPanelSession>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<PanelSession?> ValidateAsync(string cookieValue, DateTimeOffset now, CancellationToken ct = default) => Task.FromResult<PanelSession?>(null);

    /// <inheritdoc />
    public Task RevokeAsync(string sessionId, CancellationToken ct = default) => Task.CompletedTask;
}
