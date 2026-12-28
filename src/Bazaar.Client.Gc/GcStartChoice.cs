using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;

namespace Bazaar.Client.Gc;

/// <summary>
/// Chooses the group chat a desktop head opens when no <c>--dev-gc</c> or <c>BAZAAR_GC</c> names one, and fetches the GC list over a short wire
/// connection (docs/design/02, GC list [PROPOSED]; docs/design/01, <c>gc.default_gc_rule</c>). The start-up choice itself is cached (<see cref="ChooseCached"/>); <see cref="Pick"/> is for the list once it has loaded.
/// </summary>
public static class GcStartChoice
{
    /// <summary>The GC to open: the remembered one when it is still in the list, else the server's default. Null when neither applies.</summary>
    public static Guid? Pick(GcListReply reply, Guid? remembered)
    {
        ArgumentNullException.ThrowIfNull(reply);
        if (remembered is { } r && reply.Items.Any(i => i.GcId == r)) return r;
        return reply.DefaultGcId;
    }

    /// <summary>
    /// Asks the server for the caller's GCs over its own connection, which is closed when the answer comes back. The token is sent in
    /// <c>hello</c> and is never logged.
    /// </summary>
    /// <exception cref="WireRequestException">The server refused the request.</exception>
    /// <exception cref="OperationCanceledException">The budget ran out.</exception>
    public static async Task<GcListReply> FetchAsync(Uri server, string token, string deviceClass, string clientBuild, TimeProvider time, CancellationToken cancellationToken = default) =>
        (await FetchCoreAsync(server, token, deviceClass, clientBuild, time, peers: false, cancellationToken).ConfigureAwait(false)).Reply;

    /// <summary>
    /// Like <see cref="FetchAsync"/>, and on the same connection also reads the members of each direct message (<c>gc.members</c>), so the
    /// rail can show the peer's avatar in their hue (<see cref="GcRailPeers"/>).
    /// </summary>
    /// <exception cref="WireRequestException">The server refused the list request.</exception>
    /// <exception cref="OperationCanceledException">The budget ran out.</exception>
    public static Task<GcRailFeed> FetchRailAsync(Uri server, string token, string deviceClass, string clientBuild, TimeProvider time, CancellationToken cancellationToken = default) =>
        FetchCoreAsync(server, token, deviceClass, clientBuild, time, peers: true, cancellationToken);

    private static async Task<GcRailFeed> FetchCoreAsync(Uri server, string token, string deviceClass, string clientBuild, TimeProvider time, bool peers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceClass);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientBuild);
        ArgumentNullException.ThrowIfNull(time);

        var client = new WireClient(
            new WebSocketWireTransportFactory(server),
            new JsonWireCodec(),
            new InMemoryCursorStore(),
            new WireClientOptions
            {
                DeviceId = $"{deviceClass}-{Environment.MachineName}",
                DeviceClass = deviceClass,
                ClientBuild = clientBuild,
                Credential = token,
            },
            time);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var run = client.RunAsync(stop.Token);
        try
        {
            var reply = await new GcListSource(client).ListAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!peers) return new GcRailFeed(reply, new Dictionary<Guid, GcRailMember>());
            var found = await GcRailPeers.FindAsync(
                reply,
                client.PrincipalId,
                (gc, ct) => client.RequestAsync<GcMembersRequest, GcMembersReply>(WireTypes.GcMembers, new GcMembersRequest(gc), ct),
                cancellationToken).ConfigureAwait(false);
            return new GcRailFeed(reply, found);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            try
            {
                await run.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The connection is already finished with; a late failure changes nothing.
            }
        }
    }

    /// <summary>
    /// The start-up choice for a head, made without a server call so the window paints at once: the group chat remembered for this server, or
    /// null (the window opens on the Dashboard). Whether the person is still a member is settled afterwards by the GC list, which loads in the
    /// background and offers the server's default chat (docs/design/28, first paint from cache).
    /// </summary>
    public static Guid? ChooseCached(Guid? remembered) => remembered;
}
