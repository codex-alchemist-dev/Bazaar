using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Wire;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Gc.Model;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Wire.Connection;
using Bazaar.Server.Wire.Sync;
using Cdax.Settings;

namespace Bazaar.Server.Gc.Wire;

/// <summary>
/// <c>gc.archive</c> [PROPOSED, docs/design/01 "Attachments, embeds, archiving"]: archives a GC. The owner or the GC creator (the planner decides).
/// One <c>system</c> event records it and <c>archived_at</c> is stamped in the same transaction. Nothing is deleted and children
/// are not archived.
/// </summary>
public sealed class GcArchiveHandler(IGcLogWriter writer, IGcReadAccess access, IGcMembershipSource source) : IWireRequestHandler
{
    /// <inheritdoc />
    public string Type => WireTypes.GcArchive;

    /// <inheritdoc />
    public ValueTask<WireReply> HandleAsync(WireRequestContext context, CancellationToken cancellationToken)
    {
        var request = context.Payload<GcArchive>();
        return GcArchiveWire.ChangeAsync(
            context, writer, access, source, request.GcId, GcArchiveChange.Archive,
            (snapshot, actor) => GcMembershipPlanner.PlanArchive(snapshot.Gc, actor, DateTimeOffset.UtcNow),
            cancellationToken);
    }
}

/// <summary>
/// <c>gc.unarchive</c> [PROPOSED]: unarchives a GC. The owner always may; any active member may when <c>gc.unarchive_policy</c> is
/// <c>any-member</c>. A settings store that cannot answer, or is not registered, means owner only.
/// </summary>
public sealed class GcUnarchiveHandler(
    IGcLogWriter writer,
    IGcReadAccess access,
    IGcMembershipSource source,
    ISettingStore? settings = null) : IWireRequestHandler
{
    /// <inheritdoc />
    public string Type => WireTypes.GcUnarchive;

    /// <inheritdoc />
    public async ValueTask<WireReply> HandleAsync(WireRequestContext context, CancellationToken cancellationToken)
    {
        var request = context.Payload<GcUnarchive>();
        var policy = await PolicyAsync(cancellationToken).ConfigureAwait(false);
        return await GcArchiveWire.ChangeAsync(
            context, writer, access, source, request.GcId, GcArchiveChange.Unarchive,
            (snapshot, actor) => GcMembershipPlanner.PlanUnarchive(snapshot.Gc, snapshot.Members, actor, policy),
            cancellationToken).ConfigureAwait(false);
    }

    // Fails closed: anything but a clean read of "any-member" is owner only.
    private async ValueTask<GcUnarchivePolicy> PolicyAsync(CancellationToken ct)
    {
        if (settings is null)
            return GcUnarchivePolicy.Owner;
        try
        {
            return await settings.GetAsync(GcSettings.UnarchivePolicyKey, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return GcUnarchivePolicy.Owner;
        }
    }
}

/// <summary>
/// The shared path for archive and unarchive: read access (an archived GC is still readable, a stranger sees not found), plan, append
/// the system event with the archive change and the planned head, and plan again from a fresh read when the head moved.
/// </summary>
internal static class GcArchiveWire
{
    private const int _maxAttempts = 3;

    public static async ValueTask<WireReply> ChangeAsync(
        WireRequestContext context,
        IGcLogWriter writer,
        IGcReadAccess access,
        IGcMembershipSource source,
        Guid gcId,
        GcArchiveChange change,
        Func<GcMembershipSnapshot, GcViewer, GcPlanResult> plan,
        CancellationToken ct)
    {
        var principal = context.Connection.Principal;
        var clientMsgId = context.Request.Id;
        if (string.IsNullOrEmpty(clientMsgId))
            return WireReply.Fail(WireErrorCodes.BadRequest, "An archive change needs a request id.");
        if (clientMsgId.Length > AppendRequest.MaxClientMsgIdLength)
            return WireReply.Fail(WireErrorCodes.BadRequest, "The request id is too long.");

        var viewer = GcWirePrincipals.PrincipalOf(principal);
        var grant = await access.GetGrantAsync(gcId, viewer, ct).ConfigureAwait(false);
        if (!grant.Allowed)
            return WireReply.Fail(WireErrorCodes.NotFound);

        var actor = new GcViewer(principal.Id, viewer.Kind);
        for (var attempt = 1; attempt <= _maxAttempts; attempt++)
        {
            var snapshot = await source.LoadAsync(gcId, ct).ConfigureAwait(false);
            if (snapshot is null)
                return WireReply.Fail(WireErrorCodes.NotFound);

            var planned = plan(snapshot, actor);
            if (!planned.Succeeded)
                return WireReply.Fail(WireErrorCodes.BadRequest, RefusalText(planned.Refusal!.Value));

            var ev = planned.Event!;
            var append = new AppendRequest(
                gcId, ev.Kind, GcMembershipWire.AuthorKindOf(viewer.Kind), principal.Id, GcMembershipWire.TrustOf(viewer.Kind), clientMsgId)
            {
                PayloadJson = ev.PayloadJson,
                Archive = change,
                ExpectedHeadSeq = snapshot.HeadSeq,
            };

            try
            {
                var result = await writer.AppendAsync(append, ct).ConfigureAwait(false);
                return WireReply.Ok(context.Connection.Codec, new GcArchiveResult(result.Seq));
            }
            catch (GcStaleHeadException)
            {
                continue;
            }
            catch (GcNotFoundException)
            {
                return WireReply.Fail(WireErrorCodes.NotFound);
            }
            catch (GcArchivedException)
            {
                return WireReply.Fail(WireErrorCodes.BadRequest, "The GC is already archived.");
            }
        }

        return WireReply.Fail(WireErrorCodes.BadRequest, "The GC changed while the change was planned. Try again.");
    }

    private static string RefusalText(GcPlanRefusal reason) => reason switch
    {
        GcPlanRefusal.NotPermitted => "Not permitted to make that change.",
        GcPlanRefusal.AlreadyArchived => "The GC is already archived.",
        GcPlanRefusal.NotArchived => "The GC is not archived.",
        _ => "The change was refused.",
    };
}
