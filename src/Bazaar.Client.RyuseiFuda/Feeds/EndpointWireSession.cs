using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Abstractions.Wire;

namespace Bazaar.Client.RyuseiFuda.Feeds;

/// <summary>
/// A short-lived connection to the server for one pane read: it connects, sends the request, and disconnects. The credential is read
/// from the endpoint when the connection opens, so a signed-in token is always the current one. A refused endpoint or a server
/// error is raised as <see cref="PaneModelException"/>; a timeout surfaces as the cancellation the head reports.
/// </summary>
public sealed class EndpointWireSession(ServerEndpoint endpoint, string deviceId, string deviceClass, string clientBuild, Func<ServerEndpoint, ICursorStore, string, string, string, WireClient> createClient) : IWireSession
{
    /// <summary>How long one pane read may take before the pane falls back to its empty model.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <inheritdoc />
    public async Task<T> RunAsync<T>(Func<IWireRequester, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        var refusal = endpoint.RefusalReason();
        if (refusal is not null)
        {
            throw new PaneModelException(refusal);
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(Timeout);
        var client = createClient(endpoint, new InMemoryCursorStore(), deviceId, deviceClass, clientBuild);
        var running = client.RunAsync(stop.Token);
        try
        {
            return await work(client, stop.Token).ConfigureAwait(false);
        }
        catch (WireRequestException exception)
        {
            throw new PaneModelException($"the server refused the pane read ({exception.Error.Code})");
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            try
            {
                await running.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The disconnect is the expected end of the run.
            }
        }
    }
}
