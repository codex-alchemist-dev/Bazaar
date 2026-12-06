using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.Server.Layout;

/// <summary>
/// <c>ui.get</c> (doc 02): answers with the profile of the connection's own principal and device class. The request fields are
/// hints; the reply carries every posture so the client switches with no round trip. The device class comes from the
/// authenticated connection, never from the request, so a client cannot ask for another class's profile.
/// </summary>
public sealed class UiGetWireHandler : IWireRequestHandler
{
    private readonly IUiProfileProvider _provider;

    /// <param name="provider">The profile builder.</param>
    public UiGetWireHandler(IUiProfileProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _provider = provider;
    }

    /// <inheritdoc />
    public string Type => WireTypes.UiGet;

    /// <inheritdoc />
    public async ValueTask<WireReply> HandleAsync(WireRequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            _ = context.Payload<UiGet>();
        }
        catch (WireFormatException)
        {
            return WireReply.Fail(WireErrorCodes.BadRequest, "The ui.get request does not fit its schema.");
        }

        var ui = new UiProfileContext(context.Connection.DeviceClass, context.Connection.Principal.Id.ToString("N"));
        var profile = await _provider.GetAsync(ui, cancellationToken).ConfigureAwait(false);
        return WireReply.Ok(context.Connection.Codec, profile);
    }
}
