using System.Security.Cryptography;
using System.Text;
using Bazaar.ModuleRebuild;
using Bazaar.Server.Security.Approvals;

namespace Bazaar.Server.Identity.Signing;

/// <summary>
/// The owner's Tier 2 approval for the signatures of one module rebuild (BAZAAR-COMPONENTS section 3, custody option A). It files one
/// approval per selection revision and module set (asking again for the same selection finds the same row), answers pending until the owner
/// decides, and answers approved only for a device-signed decision, which it spends. A denial, an expiry, an unsigned decision, a missing
/// row and a store fault are never an approval.
/// </summary>
public sealed class OwnerRebuildSigningApproval(IOwnerApprovalEnqueuer enqueuer, IApprovalStore approvals, TimeProvider time) : IRebuildSigningApproval
{
    /// <summary>The tool name the approval is filed under.</summary>
    public const string Tool = "module-rebuild.sign";

    private const int _maxAttempts = 50;

    /// <inheritdoc />
    public async Task<RebuildApproval> RequestAsync(RebuildRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string set = string.Join('\n', request.SelectedModuleIds.OrderBy(m => m, StringComparer.Ordinal));
        string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(set)))[..16];
        string summary = $"Sign the rebuild for module selection revision {request.SelectionRevision} ({request.SelectedModuleIds.Count} modules, set {digest}). It covers the signatures of this one rebuild, runs once, only after you approve.";
        try
        {
            // A spent approval stays in the queue under its key, so a later rebuild of the same selection files the next numbered ask.
            for (int attempt = 1; attempt <= _maxAttempts; attempt++)
            {
                string key = $"{Tool}.r{request.SelectionRevision}.{digest}.n{attempt}";
                Guid id = await enqueuer.EnqueueAsync(new OwnerApprovalEnqueueRequest(OwnerSigningApprovalGate.ApprovalAgent, Tool, key, summary), ct).ConfigureAwait(false);
                ApprovalRequest? row = await approvals.GetAsync(id, ct).ConfigureAwait(false);
                if (row is null || !string.Equals(row.Tool, Tool, StringComparison.Ordinal))
                {
                    return RebuildApproval.Pending;
                }

                if (row.Status == ApprovalStatus.Consumed)
                {
                    continue;
                }

                if (row.Status is ApprovalStatus.Denied or ApprovalStatus.Expired || (row.Status == ApprovalStatus.Pending && row.ExpiresAt <= time.GetUtcNow()))
                {
                    return RebuildApproval.Denied;
                }

                if (row.Status != ApprovalStatus.Approved
                    || row.ExpiresAt <= time.GetUtcNow()
                    || row.Signature is not { Length: > 0 }
                    || string.IsNullOrEmpty(row.DecidedBy)
                    || string.IsNullOrEmpty(row.DeviceId))
                {
                    return RebuildApproval.Pending;
                }

                bool spent = await approvals.TryReplaceAsync(id, ApprovalStatus.Approved, row with { Status = ApprovalStatus.Consumed, ConsumedAt = time.GetUtcNow() }, ct).ConfigureAwait(false);
                return spent ? RebuildApproval.Approved : RebuildApproval.Pending;
            }

            return RebuildApproval.Pending;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return RebuildApproval.Pending;
        }
    }
}
