using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Wire;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Edit;
using Bazaar.Server.Gc.Model;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.Server.Gc.Wire;

/// <summary>
/// <c>gc.edit</c>: replaces the text of a message the sender wrote. The sender must be the original author and must still
/// be able to write to the GC. The planner (<see cref="MessageEditPlanner"/>) makes every policy decision; this handler reads
/// the state, opens the current version, seals the new text under the author's key, and appends the event and any note.
/// </summary>
/// <remarks>
/// The edit window comes from the <c>gc.edit_window_hours</c> setting (0 means unlimited). The "acted on" input comes from the
/// registered <see cref="IGcMessageUseSource"/> ports; with none registered the "source edited after use" note is not written.
/// </remarks>
public sealed class GcEditHandler(
    IGcLogWriter writer,
    IGcBodyCodec bodies,
    IGcWriteAccess access,
    IGcEditSource source,
    Cdax.Settings.ISettingStore settings,
    TimeProvider? timeProvider = null,
    IEnumerable<IGcMessageUseSource>? useSources = null) : IWireRequestHandler
{
    private readonly GcMessageEditor _editor = new(writer, bodies, source, settings, timeProvider, useSources);

    /// <inheritdoc />
    public string Type => WireTypes.GcEdit;

    /// <inheritdoc />
    public async ValueTask<WireReply> HandleAsync(WireRequestContext context, CancellationToken cancellationToken)
    {
        var request = context.Payload<GcEdit>();
        var principal = context.Connection.Principal;
        var clientMsgId = context.Request.Id;

        if (string.IsNullOrWhiteSpace(request.Text))
            return WireReply.Fail(WireErrorCodes.BadRequest, "Message text is empty.");
        if (request.Text.Length > GcSendHandler.MaxTextLength)
            return WireReply.Fail(WireErrorCodes.BadRequest, "Message text is too long.");
        if (string.IsNullOrEmpty(clientMsgId))
            return WireReply.Fail(WireErrorCodes.BadRequest, "An edit needs a request id.");

        var viewer = GcWirePrincipals.PrincipalOf(principal);
        if (!await access.CanWriteAsync(request.GcId, viewer, cancellationToken).ConfigureAwait(false))
            return WireReply.Fail(WireErrorCodes.NotFound);

        var outcome = await _editor.EditAsync(
            new GcMessageEdit(request.GcId, request.MessageId, principal.Id, viewer.Kind, request.Text, clientMsgId),
            cancellationToken).ConfigureAwait(false);

        return outcome switch
        {
            GcMessageEditAccepted accepted => WireReply.Ok(context.Connection.Codec, new GcSendResult(accepted.Seq, accepted.Version)),
            GcMessageEditRefused refused => WireReply.Fail(WireErrorCodes.BadRequest, refused.Reason),
            GcMessageEditUnopenable => WireReply.Fail(WireErrorCodes.BadRequest, "This message can no longer be edited."),
            _ => WireReply.Fail(WireErrorCodes.NotFound),
        };
    }
}
