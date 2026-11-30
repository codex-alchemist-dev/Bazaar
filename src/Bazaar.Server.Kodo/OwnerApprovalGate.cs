using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Security.Approvals;
using Cdax.Kodo.Responder;

namespace Bazaar.Server.Kodo;

/// <summary>
/// The Kodo approval gate backed by the owner's Tier 2 approvals (doc 15, doc 46 sections 14.5 and 16). The runbook executor and the incident
/// controller ask it for one step; it files one approval per request digest (asking again returns the same one), answers pending until the
/// owner decides, and reports the step-up as satisfied only when the decision carries the owner's device-key signature. A timeout, an error
/// or an unsigned approval is never an approval.
/// </summary>
public sealed class OwnerApprovalGate(IOwnerApprovalEnqueuer enqueuer, IApprovalStore approvals, TimeProvider time) : IApprovalGate
{
    /// <summary>The agent id the approvals are filed under (the same as the control approvals).</summary>
    public const string ApprovalAgent = KodoResponder.ApprovalAgent;

    /// <inheritdoc />
    public async ValueTask<ApprovalResult> RequestAsync(Cdax.Kodo.Responder.ApprovalRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        string tool = "kodo." + (IsToolName(request.Operation) ? request.Operation : "step");
        string key = "kodo.gate." + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(request.RequestDigest)))[..32];
        string summary = $"Kodo step {request.StepId} ({request.Operation}) of run {request.RunId}, risk {request.Risk}. It runs once, only after you approve.";
        Guid id = await enqueuer.EnqueueAsync(new OwnerApprovalEnqueueRequest(ApprovalAgent, tool, key, summary), cancellationToken).ConfigureAwait(false);
        string approvalId = id.ToString("N");

        Bazaar.Server.Security.Approvals.ApprovalRequest? row = await approvals.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (row is null || !string.Equals(row.Tool, tool, StringComparison.Ordinal))
        {
            return new ApprovalResult(Cdax.Kodo.Responder.ApprovalDecision.TimedOut, approvalId, request.RequestDigest, false);
        }

        if (row.Status == ApprovalStatus.Pending && row.ExpiresAt <= time.GetUtcNow())
        {
            return new ApprovalResult(Cdax.Kodo.Responder.ApprovalDecision.TimedOut, approvalId, request.RequestDigest, false);
        }

        return row.Status switch
        {
            ApprovalStatus.Pending => new ApprovalResult(Cdax.Kodo.Responder.ApprovalDecision.Pending, approvalId, request.RequestDigest, false),
            ApprovalStatus.Denied => new ApprovalResult(Cdax.Kodo.Responder.ApprovalDecision.Denied, approvalId, request.RequestDigest, false),
            ApprovalStatus.Expired => new ApprovalResult(Cdax.Kodo.Responder.ApprovalDecision.TimedOut, approvalId, request.RequestDigest, false),
            _ => await ApprovedAsync(row, id, approvalId, request.RequestDigest, cancellationToken).ConfigureAwait(false),
        };
    }

    private async ValueTask<ApprovalResult> ApprovedAsync(
        Bazaar.Server.Security.Approvals.ApprovalRequest row, Guid id, string approvalId, string digest, CancellationToken cancellationToken)
    {
        bool signed = row.Signature is { Length: > 0 } && !string.IsNullOrEmpty(row.DecidedBy) && !string.IsNullOrEmpty(row.DeviceId);
        if (signed && row.Status == ApprovalStatus.Approved)
        {
            // Spent on first use; asking again for the same digest still answers approved (the digest binds exactly one step of one run).
            await approvals.TryReplaceAsync(id, ApprovalStatus.Approved, row with { Status = ApprovalStatus.Consumed, ConsumedAt = time.GetUtcNow() }, cancellationToken).ConfigureAwait(false);
        }

        return new ApprovalResult(Cdax.Kodo.Responder.ApprovalDecision.Approved, approvalId, digest, signed);
    }

    private static bool IsToolName(string value) =>
        value.Length is > 0 and <= 100 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-') && char.IsAsciiLetterLower(value[0]);
}
