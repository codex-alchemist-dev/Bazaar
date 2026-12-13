using Avalonia.Threading;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Shell;

namespace Bazaar.Client.Linux;

/// <summary>
/// Keeps the status bar's connection chip in step with the head's shared wire connection (doc 100 section 2, doc 27 "Connection and
/// sync"): Live while it is open, Connecting before the first welcome and while it retries soon after, Offline with the age of the last
/// live moment, Update required once the server and the client share no protocol version. It reads the client once a second on the UI
/// thread; the wire has no state event of its own beyond <see cref="WireClient.Connected"/>.
/// </summary>
internal sealed class LinuxConnectionFeed : IDisposable
{
    /// <summary>How long a lost connection reads as Connecting (a quick retry) before it reads as Offline.</summary>
    internal static readonly TimeSpan RetryGrace = TimeSpan.FromSeconds(10); // not motion: the quick-retry window of the connection chip

    private readonly DispatcherTimer _timer;
    private DateTimeOffset? _lastLive;
    private readonly DateTimeOffset _started;

    private LinuxConnectionFeed(WireClient client, StatusBarModel bar, TimeProvider time)
    {
        _started = time.GetUtcNow();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; // not motion: how often the connection state is read
        _timer.Tick += (_, _) => Apply(bar, client.IsConnected, client.Stopped, time.GetUtcNow());
        Apply(bar, client.IsConnected, client.Stopped, _started);
        _timer.Start();
    }

    /// <summary>Starts following <paramref name="client"/> into <paramref name="bar"/>.</summary>
    public static LinuxConnectionFeed Follow(WireClient client, StatusBarModel bar, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(bar);
        return new LinuxConnectionFeed(client, bar, time ?? TimeProvider.System);
    }

    private void Apply(StatusBarModel bar, bool connected, WireClientStopReason? stopped, DateTimeOffset now)
    {
        if (connected)
        {
            _lastLive = now;
        }

        var (state, age) = StateOf(connected, stopped, _lastLive ?? _started, _lastLive is not null, now);
        bar.Connection = state;
        bar.CacheAge = age;
    }

    /// <summary>The chip state for one reading. Pure, for tests.</summary>
    /// <param name="connected">The wire is open now.</param>
    /// <param name="stopped">Why the wire stopped for good, or null while it runs.</param>
    /// <param name="since">The last live moment, or the start when it was never live.</param>
    /// <param name="everLive">The wire was open at least once.</param>
    /// <param name="now">The reading's time.</param>
    internal static (ConnectionState State, TimeSpan? CacheAge) StateOf(bool connected, WireClientStopReason? stopped, DateTimeOffset since, bool everLive, DateTimeOffset now)
    {
        if (stopped == WireClientStopReason.UpgradeRequired)
        {
            return (ConnectionState.UpdateRequired, null);
        }

        if (connected)
        {
            return (ConnectionState.Live, null);
        }

        var down = now - since;
        if (stopped is null && down < RetryGrace)
        {
            return (ConnectionState.Connecting, null);
        }

        return (ConnectionState.Offline, everLive ? down : null);
    }

    public void Dispose() => _timer.Stop();
}
