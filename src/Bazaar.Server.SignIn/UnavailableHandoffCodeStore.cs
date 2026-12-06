using Bazaar.Degradation;
using Cdax.Identity;

namespace Bazaar.Server.SignIn;

/// <summary>
/// <see cref="IHandoffCodeStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback; doc 51 "Shared handoff
/// store"). A code cannot be kept, so issuing one throws <see cref="PartUnavailableException"/> and redeeming any code answers null
/// (unknown), which every caller already treats as a refused sign-in. Fail closed: no credential exists that nothing can verify.
/// </summary>
public sealed class UnavailableHandoffCodeStore(DegradedPart part) : IHandoffCodeStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<string> IssueAsync(SignInIdentity identity, string audience, DateTimeOffset now, CancellationToken ct = default) =>
        Task.FromException<string>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<SignInIdentity?> RedeemAsync(string code, string audience, DateTimeOffset now, CancellationToken ct = default) =>
        Task.FromResult<SignInIdentity?>(null);
}
