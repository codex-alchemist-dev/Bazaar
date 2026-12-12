namespace Bazaar.Server.OpsFeed;

/// <summary>
/// Reports a feed write failure on standard error once per failing stretch, so a full disk does not flood the console and the server is
/// never affected. Never logs through <c>ILogger</c> (the log provider feeds this feed) and never prints the exception text.
/// </summary>
internal sealed class FeedFailure(string area)
{
    private int _reported;

    public void Failed(Exception ex)
    {
        if (Interlocked.Exchange(ref _reported, 1) == 0)
        {
            Console.Error.WriteLine($"ops-feed: {area} write failed ({ex.GetType().FullName}); the feed keeps going and the server is not affected.");
        }
    }

    public void Succeeded() => Volatile.Write(ref _reported, 0);
}
