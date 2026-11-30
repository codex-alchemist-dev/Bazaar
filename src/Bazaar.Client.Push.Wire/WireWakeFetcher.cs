using System.Threading.Channels;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Push;

/// <summary>The part of the signed-in wire connection a wake fetch needs (doc 02, content-free wake; doc 29 Background delivery).</summary>
public interface IWakeFeed
{
    /// <summary>Number of connections opened so far.</summary>
    int ConnectionCount { get; }

    /// <summary>The streams this device follows, from the saved cursors. Empty before the first sign-in.</summary>
    IReadOnlyList<string> FollowedStreams { get; }

    /// <summary>Messages applied from the cursors, duplicates already removed.</summary>
    ChannelReader<WireGcMessage> Messages { get; }

    /// <summary>Subscribes to a stream from its cursor, now and on every reconnect.</summary>
    Task SubscribeAsync(string stream, CancellationToken cancellationToken);
}

/// <summary>
/// Fetches what a bare wake points at over the signed-in connection (doc 29, DECISIONS-LOG round 5, C41). The wake carries no
/// content, so the kind is ignored here: the fetch subscribes the followed streams from their cursors, waits for the connection
/// to open and counts the messages that arrive until the stream is quiet. When a chat view is already reading
/// <see cref="IWakeFeed.Messages"/> in the foreground it takes them first and the count is zero, which is right: nothing needs
/// a notification. doc 94 (notifications registry) is PROPOSED; this is the receiving side only.
/// </summary>
public sealed class WireWakeFetcher(IWakeFeed feed, TimeSpan connectTimeout, TimeSpan quiet) : IWakeFetcher
{
    /// <inheritdoc />
    public async Task<WakeFetchResult> FetchAsync(WakeKind kind, CancellationToken ct)
    {
        foreach (var name in feed.FollowedStreams)
        {
            await feed.SubscribeAsync(name, ct).ConfigureAwait(false);
        }

        using var connectLimit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connectLimit.CancelAfter(connectTimeout);
        try
        {
            while (feed.ConnectionCount == 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), connectLimit.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("The server did not accept the wake fetch connection in time.");
        }

        var count = 0;
        while (true)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(quiet);
            try
            {
                if (!await feed.Messages.WaitToReadAsync(wait.Token).ConfigureAwait(false))
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                break;
            }

            while (feed.Messages.TryRead(out _))
            {
                count++;
            }
        }

        return new WakeFetchResult(count);
    }
}

/// <summary>Adapts the head's one <see cref="WireClient"/> to <see cref="IWakeFeed"/>.</summary>
public sealed class WireClientWakeFeed(WireClient client, Func<IReadOnlyList<string>> followed) : IWakeFeed
{
    /// <inheritdoc />
    public int ConnectionCount => client.ConnectionCount;

    /// <inheritdoc />
    public IReadOnlyList<string> FollowedStreams => followed();

    /// <inheritdoc />
    public ChannelReader<WireGcMessage> Messages => client.Messages;

    /// <inheritdoc />
    public Task SubscribeAsync(string stream, CancellationToken cancellationToken) => client.SubscribeAsync(stream, cancellationToken);
}
