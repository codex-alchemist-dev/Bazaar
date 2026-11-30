using Bazaar.Approvals;
using Bazaar.Contracts.Wire;
using Bazaar.Erasure.Abstractions;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.Erasure;

/// <summary>
/// <c>erasure.erase</c> (doc 01 C01, doc 15 approvals). Only the authenticated owner may ask, and the request must carry the owner
/// device's signature for this person; <see cref="OwnerErasureService"/> verifies it before anything is destroyed. A refusal says
/// nothing about why (the signature check is the same answer for every failure), so the handler never reveals key or person state.
/// </summary>
public sealed class ErasureEraseHandler(IOwnerErasureService service) : IWireRequestHandler
{
    /// <inheritdoc />
    public string Type => WireTypes.ErasureErase;

    /// <inheritdoc />
    public async ValueTask<WireReply> HandleAsync(WireRequestContext context, CancellationToken cancellationToken)
    {
        var principal = context.Connection.Principal;
        if (principal.Kind != "owner")
            return WireReply.Fail(WireErrorCodes.Unauthorized);

        var request = context.Payload<ErasureEraseRequest>();
        if (request.PersonId == Guid.Empty || request.Nonce is null || request.Signature is null || string.IsNullOrEmpty(request.DeviceId))
            return WireReply.Fail(WireErrorCodes.BadRequest, "An erasure needs a person, a device, a nonce and a signature.");

        var payload = new OwnerPayload(
            ErasureArgs.EraseAction,
            request.ApprovalId,
            ErasureArgs.EraseHash(request.PersonId),
            HeadSha: null,
            principal.Id,
            request.DeviceId,
            request.IssuedAt,
            request.ExpiresAt,
            request.Nonce);

        ErasureRequestOutcome outcome;
        try
        {
            outcome = await service.EraseAsync(principal.Id, request.PersonId, new OwnerErasureApproval(payload, request.Signature), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            // OwnerSignedPayload refuses a device id or nonce of a disallowed shape.
            return WireReply.Fail(WireErrorCodes.BadRequest);
        }

        if (outcome.Refusal is not null)
            return WireReply.Ok(context.Connection.Codec, new ErasureEraseReply(ErasureStatuses.Refused, false, 0, []));

        var report = outcome.Report!;
        var status = report.KeyOutcome == PersonKeyOutcome.HeldQueued
            ? ErasureStatuses.Held
            : report.IsComplete ? ErasureStatuses.Done : ErasureStatuses.Incomplete;
        return WireReply.Ok(context.Connection.Codec, new ErasureEraseReply(status, report.IsComplete, report.Tombstones?.Appended ?? 0, [.. report.Failures]));
    }
}
