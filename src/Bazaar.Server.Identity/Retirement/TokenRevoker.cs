using Bazaar.Contracts.Soul;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Souls.Retirement;

namespace Bazaar.Server.Identity.Retirement;

/// <summary>
/// Revokes the agent's credential leases, App tokens and VMs during Soul retirement by calling
/// <see cref="IIdentityService.RevokeAsync"/> with an <see cref="AgentRevocation"/> (docs/design/14, "Kill switch").
/// Identity exposes no API that reports whether any App installation token was still outstanding, so this step always
/// reports <see cref="RetirementStepStatus.Done"/> once the revocation call returns; a failure throws.
/// </summary>
public sealed class TokenRevoker(IIdentityService identity) : ITokenRevoker
{
    private readonly IIdentityService _identity = identity ?? throw new ArgumentNullException(nameof(identity));

    /// <inheritdoc />
    public async Task<RetirementStepStatus> RevokeAsync(SoulRetirementSubject subject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);

        await _identity.RevokeAsync(new AgentRevocation(subject.AgentId.ToString("D")), cancellationToken).ConfigureAwait(false);
        return RetirementStepStatus.Done;
    }
}
