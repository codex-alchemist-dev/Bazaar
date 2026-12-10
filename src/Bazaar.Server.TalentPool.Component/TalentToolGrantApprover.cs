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
    IEnumerable<IToolGrantApprovalListener>? listeners = null)
{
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
        foreach (var listener in listeners ?? [])
        {
            try
            {
                await listener.OnApprovedAsync(template.TemplateId, template.Version, approvedBy, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The approval stands. A listener that failed leaves its work parked; its own fallback (applying the setup plan again) finishes it.
            }
        }

        return ToolGrantApprovalResult.Approved;
    }
}
