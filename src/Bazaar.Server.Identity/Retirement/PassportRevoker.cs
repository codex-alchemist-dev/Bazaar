using Bazaar.Contracts.Soul;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Souls.Retirement;

namespace Bazaar.Server.Identity.Retirement;

/// <summary>
/// Revokes the agent's active Passport credential leases during Soul retirement (docs/design/07, "Retirement";
/// docs/design/14, "Kill switch"). Idempotent: when the agent has no active lease, nothing is revoked and the step reports
/// <see cref="RetirementStepStatus.AlreadyDone"/>.
/// </summary>
public sealed class PassportRevoker(ICredentialLeaseStore leases) : IPassportRevoker
{
    private readonly ICredentialLeaseStore _leases = leases ?? throw new ArgumentNullException(nameof(leases));

    /// <inheritdoc />
    public async Task<RetirementStepStatus> RevokeAsync(SoulRetirementSubject subject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);

        var agentId = subject.AgentId.ToString("D");
        var active = await _leases.ListActiveAsync(agentId, cancellationToken).ConfigureAwait(false);
        if (active.Count == 0)
        {
            return RetirementStepStatus.AlreadyDone;
        }

        await _leases.RevokeAgentAsync(agentId, cancellationToken).ConfigureAwait(false);
        return RetirementStepStatus.Done;
    }
}
