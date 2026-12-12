using System.Security.Cryptography;
using System.Text;
using Bazaar.Approvals;

namespace Bazaar.Server.TalentPool.Component;

/// <summary>
/// The owner approval flow for a template's tool grants (docs/design/25, docs/design/15 Tier 2; owner signature per doc 32 section 5a).
/// The owner's device signs an <see cref="OwnerPayload"/> for action <see cref="Action"/> whose args hash covers the template version
/// and its exact tool list. Only a valid signature through <see cref="IOwnerSignatureVerifier"/> records the grant. A hire vote
/// never does. After a grant is recorded, the listeners are told so a hire parked for the signature can finish.
/// </summary>
public sealed class TalentToolGrantApprover(
    ITalentTemplateStore templates,
    IOwnerSignatureVerifier verifier,
    IToolGrantRecorder approvals,
    TimeProvider time,
    IEnumerable<IToolGrantApprovalListener>? listeners = null,
    Bazaar.Server.Council.Hiring.IHireDecisionStore? hires = null)
{
    /// <summary>The owner-signed action name for a named tool bundle (doc 15, PROPOSED).</summary>
    public const string BundleAction = "talent.tool_bundle";

    /// <summary>The args hash the owner's device must sign for a bundle: SHA-256 of <c>bundle:</c> and the id, a newline and the tool-list hash of the catalog's list.</summary>
    public static byte[]? BundleArgsHashFor(string bundleId) =>
        ToolBundleCatalog.ToolsOf(bundleId) is { } tools
            ? SHA256.HashData(Encoding.UTF8.GetBytes("bundle:" + bundleId + "\n" + TalentToolGrantHash.ToolsSha(tools)))
            : null;

    /// <summary>
    /// Verifies the owner's signed payload for a named bundle and records the grant approval for every Released template whose whole allowlist lies inside the bundle.
    /// A template asking for anything outside it is left alone. Without a hire store nothing is Released, so nothing is recorded.
    /// </summary>
    /// <returns><see cref="BundleApprovalOutcome"/>: the result, and the number of templates covered.</returns>
    public async Task<BundleApprovalOutcome> ApproveBundleAsync(string bundleId, OwnerPayload payload, byte[] signature, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(signature);

        var expected = BundleArgsHashFor(bundleId);
        if (expected is null)
        {
            return new BundleApprovalOutcome(ToolGrantApprovalResult.NothingToApprove, 0);
        }

        if (payload.Action != BundleAction || !CryptographicOperations.FixedTimeEquals(payload.ArgsHash, expected))
        {
            return new BundleApprovalOutcome(ToolGrantApprovalResult.PayloadMismatch, 0);
        }

        if (await verifier.VerifyAsync(payload, signature, time.GetUtcNow(), ct).ConfigureAwait(false) != OwnerSignatureVerdict.Valid)
        {
            return new BundleApprovalOutcome(ToolGrantApprovalResult.SignatureRefused, 0);
        }

        var approvedBy = payload.HumanId.ToString("D");
        var covered = 0;
        if (hires is not null)
        {
            foreach (var t in await templates.ListLatestAsync(ct).ConfigureAwait(false))
            {
                if (!ToolBundleCatalog.Covers(bundleId, t.Manifest.ToolAllowlist)
                    || await hires.FindAsync(t.HireKey, ct).ConfigureAwait(false) is not { Status: Bazaar.Server.Council.Hiring.HireStatus.Released })
                {
                    continue;
                }

                await approvals.RecordAsync(t.HireKey, t.Manifest.ToolAllowlist, approvedBy, ct).ConfigureAwait(false);
                covered++;
                await NotifyAsync(t.TemplateId, t.Version, approvedBy, ct).ConfigureAwait(false);
            }
        }

        return new BundleApprovalOutcome(ToolGrantApprovalResult.Approved, covered);
    }

    private async Task NotifyAsync(string templateId, int version, string approvedBy, CancellationToken ct)
    {
        foreach (var listener in listeners ?? [])
        {
            try
            {
                await listener.OnApprovedAsync(templateId, version, approvedBy, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The approval stands; the listener's own fallback finishes its work.
            }
        }
    }

    /// <summary>The owner-signed action name.</summary>
    public const string Action = "talent.tool_grant";

    /// <summary>The args hash the owner's device must sign for a template version: SHA-256 of <c>hire_key</c>, a newline and the tool-list hash.</summary>
    public static byte[] ArgsHashFor(string hireKey, IReadOnlyList<string> tools) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(hireKey + "\n" + TalentToolGrantHash.ToolsSha(tools)));

    /// <summary>Verifies the owner's signed payload and records the approval for the stored tool list of that version.</summary>
    /// <returns>The outcome. Only <see cref="ToolGrantApprovalResult.Approved"/> records anything.</returns>
    public async Task<ToolGrantApprovalResult> ApproveAsync(
        string templateId, int version, OwnerPayload payload, byte[] signature, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(signature);

        var template = await templates.FindAsync(templateId, version, ct).ConfigureAwait(false);
        if (template is null || template.Manifest.ToolAllowlist.Count == 0)
        {
            return ToolGrantApprovalResult.NothingToApprove;
        }

        var expected = ArgsHashFor(template.HireKey, template.Manifest.ToolAllowlist);
        if (payload.Action != Action || !CryptographicOperations.FixedTimeEquals(payload.ArgsHash, expected))
        {
            return ToolGrantApprovalResult.PayloadMismatch;
        }

        var verdict = await verifier.VerifyAsync(payload, signature, time.GetUtcNow(), ct).ConfigureAwait(false);
        if (verdict != OwnerSignatureVerdict.Valid)
        {
            return ToolGrantApprovalResult.SignatureRefused;
        }

        var approvedBy = payload.HumanId.ToString("D");
        await approvals.RecordAsync(template.HireKey, template.Manifest.ToolAllowlist, approvedBy, ct).ConfigureAwait(false);
        await NotifyAsync(template.TemplateId, template.Version, approvedBy, ct).ConfigureAwait(false);

        return ToolGrantApprovalResult.Approved;
    }
}
