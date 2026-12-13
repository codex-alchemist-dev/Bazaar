using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Bazaar.Approvals;
using Bazaar.Server.PsychWard.Abstractions;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.PsychWard.Http;

/// <summary>How an owner ward action ended.</summary>
public enum WardOwnerActionResult
{
    /// <summary>The stay changed.</summary>
    Done,

    /// <summary>The signed payload does not name this action and agent.</summary>
    PayloadMismatch,

    /// <summary>The signature, device, owner, lifetime or nonce check failed.</summary>
    SignatureRefused,

    /// <summary>The ward refused (already admitted, no stay, minimum stay not passed). <see cref="WardOwnerActionOutcome.Reason"/> says why.</summary>
    Refused,
}

/// <summary>The result of an owner ward action.</summary>
/// <param name="Result">The result.</param>
/// <param name="Reason">The ward's refusal text for <see cref="WardOwnerActionResult.Refused"/>; otherwise null.</param>
public sealed record WardOwnerActionOutcome(WardOwnerActionResult Result, string? Reason = null);

/// <summary>
/// Owner admit and discharge for the Psych Ward (doc 26 section 1: "the owner can always admit or discharge"). Each call carries an
/// owner-signed payload like every other owner action (doc 29 Approvals): the signature binds the action and the agent, so a bearer
/// token alone changes nothing. Every attempt is audited, with the outcome and no signature material. An admit is an owner
/// referral, so it works under <c>ward.admission_mode = owner_only</c>. A discharge keeps the minimum stay.
/// </summary>
public sealed class WardOwnerActions(
    IPsychWardService ward,
    IOwnerSignatureVerifier verifier,
    IAuditLog audit,
    TimeProvider time)
{
    /// <summary>Signed action name for an admit.</summary>
    public const string AdmitAction = "ward.admit";

    /// <summary>Signed action name for a discharge.</summary>
    public const string DischargeAction = "ward.discharge";

    /// <summary>Audit actor.</summary>
    public const string AuditActor = "psych-ward";

    /// <summary>The args hash an owner signs: the action and the agent.</summary>
    public static byte[] ArgsHashFor(string action, Guid agentId) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"{action}\n{agentId:D}"));

    /// <summary>Admits the agent as an owner referral.</summary>
    public Task<WardOwnerActionOutcome> AdmitAsync(Guid agentId, OwnerPayload payload, byte[] signature, CancellationToken ct) =>
        RunAsync(AdmitAction, agentId, payload, signature, ct);

    /// <summary>Discharges the agent's active stay as the owner.</summary>
    public Task<WardOwnerActionOutcome> DischargeAsync(Guid agentId, OwnerPayload payload, byte[] signature, CancellationToken ct) =>
        RunAsync(DischargeAction, agentId, payload, signature, ct);

    private async Task<WardOwnerActionOutcome> RunAsync(string action, Guid agentId, OwnerPayload payload, byte[] signature, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(signature);

        if (payload.Action != action || !CryptographicOperations.FixedTimeEquals(payload.ArgsHash, ArgsHashFor(action, agentId)))
        {
            await AuditAsync(action, agentId, payload.HumanId, "payload_mismatch", null, ct).ConfigureAwait(false);
            return new WardOwnerActionOutcome(WardOwnerActionResult.PayloadMismatch);
        }

        var verdict = await verifier.VerifyAsync(payload, signature, time.GetUtcNow(), ct).ConfigureAwait(false);
        if (verdict != OwnerSignatureVerdict.Valid)
        {
            await AuditAsync(action, agentId, payload.HumanId, "signature_refused:" + verdict, null, ct).ConfigureAwait(false);
            return new WardOwnerActionOutcome(WardOwnerActionResult.SignatureRefused);
        }

        var outcome = action == AdmitAction
            ? await ward.AdmitAsync(agentId, WardTrigger.OwnerReferral, "Admitted by the owner.", ct).ConfigureAwait(false)
            : await ward.DischargeAsync(agentId, new DischargeRequest(IsOwner: true), ct).ConfigureAwait(false);

        await AuditAsync(action, agentId, payload.HumanId, outcome.Accepted ? "done" : "refused", outcome.Refusal, ct).ConfigureAwait(false);
        return outcome.Accepted
            ? new WardOwnerActionOutcome(WardOwnerActionResult.Done)
            : new WardOwnerActionOutcome(WardOwnerActionResult.Refused, outcome.Refusal);
    }

    private Task AuditAsync(string action, Guid agentId, Guid humanId, string result, string? reason, CancellationToken ct)
    {
        var payload = new JsonObject
        {
            ["action"] = action,
            ["agent_id"] = agentId.ToString("D"),
            ["human_id"] = humanId.ToString("D"),
            ["result"] = result,
            ["reason"] = reason,
        };
        return audit.AppendAsync(new AuditEntry(time.GetUtcNow(), AuditActor, "ward.owner_action", payload.ToJsonString(), humanId.ToString("D")), ct);
    }
}
