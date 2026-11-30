namespace Bazaar.Contracts.Wire;

/// <summary>
/// Request <c>erasure.erase</c>: the owner erases one person (docs/design/01 "Personal data and erasure" C01, docs/design/15 approvals,
/// docs/design/32 section 9). The request carries the owner device's signature over <c>erasure.erase</c> for this person, in the shared
/// owner payload shape (doc 32 section 5a). The server rebuilds the signed payload from these fields; the signer is the authenticated
/// owner, and the args hash is derived from <paramref name="PersonId"/>, so a signature for another person does not verify.
/// </summary>
/// <param name="PersonId">The person whose key is destroyed.</param>
/// <param name="ApprovalId">Unique id of this approval.</param>
/// <param name="DeviceId">The signing device.</param>
/// <param name="IssuedAt">When signed.</param>
/// <param name="ExpiresAt">When the approval lapses.</param>
/// <param name="Nonce">Single-use nonce (base64 on the wire).</param>
/// <param name="Signature">The device signature (base64 on the wire).</param>
[WirePayload(WireTypes.ErasureErase)]
public sealed record ErasureEraseRequest(
    Guid PersonId,
    Guid ApprovalId,
    string DeviceId,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    byte[] Nonce,
    byte[] Signature);

/// <summary>Values of <see cref="ErasureEraseReply.Status"/>.</summary>
public static class ErasureStatuses
{
    /// <summary>The approval was missing or refused. Nothing was erased.</summary>
    public const string Refused = "refused";

    /// <summary>An active legal hold covers the person. Nothing was erased; the request is queued, not complete.</summary>
    public const string Held = "held";

    /// <summary>The key is destroyed, the tombstones are appended and no participant failed.</summary>
    public const string Done = "done";

    /// <summary>The run finished, but a step failed or was skipped. A repeat run completes what is missing.</summary>
    public const string Incomplete = "incomplete";
}

/// <summary>Response to <c>erasure.erase</c>. This is a mechanical result, not a legal finding (doc 32 section 9).</summary>
/// <param name="Status">One of <see cref="ErasureStatuses"/>.</param>
/// <param name="Complete">True only for <see cref="ErasureStatuses.Done"/>.</param>
/// <param name="TombstonedGcs">How many group chats got a tombstone event in this run (a repeat run answers the earlier events).</param>
/// <param name="Failures">Why the erasure is incomplete; empty otherwise.</param>
[WirePayload]
public sealed record ErasureEraseReply(string Status, bool Complete, int TombstonedGcs, string[] Failures);
