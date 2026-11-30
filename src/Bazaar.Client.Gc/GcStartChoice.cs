using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;

namespace Bazaar.Client.Gc;

/// <summary>
/// Chooses the group chat a desktop head opens when no <c>--dev-gc</c> or <c>BAZAAR_GC</c> names one, and fetches the GC list over a short wire
/// connection (docs/design/02, GC list [PROPOSED]; docs/design/01, <c>gc.default_gc_rule</c>). A remembered GC is kept while the person is still a
/// member; otherwise the server's <c>defaultGcId</c> is used.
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
    public static async Task<GcListReply> FetchAsync(Uri server, string token, string deviceClass, string clientBuild, TimeProvider time, CancellationToken cancellationToken = default)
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
            return await new GcListSource(client).ListAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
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
    /// The start-up choice for a head, run before its window exists: the GC from <see cref="Pick"/>, or null when the server cannot be asked
    /// within <paramref name="budget"/> or refuses. Nothing throws.
    /// </summary>
    public static Guid? ChooseOnServer(Uri server, string token, Guid? remembered, string deviceClass, string clientBuild, TimeSpan budget)
    {
        try
        {
            using var cancellation = new CancellationTokenSource(budget);
            var reply = FetchAsync(server, token, deviceClass, clientBuild, TimeProvider.System, cancellation.Token).GetAwaiter().GetResult();
            return Pick(reply, remembered);
        }
        catch (Exception)
        {
            // An unreachable or refusing server means no chat at start-up; the GC pane shows the list once it can be reached.
            return null;
        }
    }
}
