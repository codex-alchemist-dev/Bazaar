using Bazaar.Client.Abstractions.Wire;

namespace Bazaar.Client.RyuseiFuda.Feeds;

/// <summary>
/// Runs one request-and-answer exchange over the company server's socket. A feed takes this interface so its tests can answer
/// requests without a socket; <see cref="EndpointWireSession"/> is the production one.
/// </summary>
public interface IWireSession
{
    /// <summary>Runs <paramref name="work"/> with a requester that is connected to the server for the duration of the call.</summary>
    Task<T> RunAsync<T>(Func<IWireRequester, CancellationToken, Task<T>> work, CancellationToken cancellationToken);
}
