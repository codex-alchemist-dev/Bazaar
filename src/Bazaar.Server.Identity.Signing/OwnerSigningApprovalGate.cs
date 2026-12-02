using Bazaar.Server.Security.Approvals;
using Cdax.Identity.Signing;

namespace Bazaar.Server.Identity.Signing;

/// <summary>
/// The signing key approval gate backed by the owner's Tier 2 approvals (doc 15 enqueue entry point, doc 14). Rotating a key, or reading its
/// public key when the operator asks for that, files one owner approval per operation, purpose and live key version, so an approval covers
/// one key generation and is not reused for the next. The first ask answers "not yet" (false) and the owner sees a card; a retry after the
/// owner's device-signed approval answers true once and spends the approval. A denial, an expiry, an unsigned approval, a missing row and
/// a store fault are never an approval.
/// </summary>
public sealed class OwnerSigningApprovalGate(IOwnerApprovalEnqueuer enqueuer, IApprovalStore approvals, TimeProvider time) : ISigningApprovalGate
{
    /// <summary>The agent id the approvals are filed under.</summary>
    public const string ApprovalAgent = "identity";

    /// <inheritdoc />
    public async Task<bool> ApproveAsync(SigningOperation operation, string purpose, int version, string actor, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        string verb = operation.ToString().ToLowerInvariant();
        string tool = "identity.signing." + verb;
        string key = $"identity.signing.{verb}.{purpose}.v{version}";
        string summary = $"Identity signing key '{purpose}': {verb} version {version}, asked by {Clean(actor)}. It runs once, only after you approve.";
        try
        {
            Guid id = await enqueuer.EnqueueAsync(new OwnerApprovalEnqueueRequest(ApprovalAgent, tool, key, summary), ct).ConfigureAwait(false);
            ApprovalRequest? row = await approvals.GetAsync(id, ct).ConfigureAwait(false);
            if (row is null
                || !string.Equals(row.Tool, tool, StringComparison.Ordinal)
                || row.Status != ApprovalStatus.Approved
                || row.ExpiresAt <= time.GetUtcNow()
                || row.Signature is not { Length: > 0 }
                || string.IsNullOrEmpty(row.DecidedBy)
                || string.IsNullOrEmpty(row.DeviceId))
            {
                return false;
            }

            // Spend it. Losing the compare-and-set means another caller spent it first, which is not an approval for this one.
            return await approvals.TryReplaceAsync(id, ApprovalStatus.Approved, row with { Status = ApprovalStatus.Consumed, ConsumedAt = time.GetUtcNow() }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // Bad input, an action key that belongs to another request, or the hourly cap: no approval, nothing opened.
            return false;
        }
    }

    private static string Clean(string actor)
    {
        var chars = actor.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_').Take(60).ToArray();
        return chars.Length == 0 ? "unknown" : new string(chars);
    }
}
