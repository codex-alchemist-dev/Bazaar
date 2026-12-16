using Avalonia.Threading;

namespace Bazaar.Client.Shell;

/// <summary>What the head's server connection says at one moment; <see cref="ConnectionChipFeed"/> reads it.</summary>
/// <param name="Connected">A connection is open and past its handshake.</param>
/// <param name="UpdateRequired">The server refused this build (close 4426) and the connection stopped for good.</param>
/// <param name="Stopped">The connection stopped for good for another reason: the credential was refused, the device revoked, or the head shut it.</param>
public readonly record struct ConnectionReading(bool Connected, bool UpdateRequired = false, bool Stopped = false);

/// <summary>
/// Feeds the status bar's connection chip (doc 100 section 2; doc 27 "Connection and sync": "connecting, live, offline (with cache
/// age), or update required (close 4426)") from the head's connection. It reads the connection now and every
/// <see cref="PollInterval"/>, which also moves the cache age on while offline, and writes <see cref="StatusBarModel.Connection"/> and
/// <see cref="StatusBarModel.CacheAge"/> only when what the chip says changes: the age is kept in the unit the chip shows (minutes,
/// then hours, then days), so a long outage writes once a minute, an hour or a day, never every second. The head supplies the reading,
/// so this module needs no wire types. Both desktop heads use it, so they say the same thing: a quick retry within
/// <see cref="RetryGrace"/> reads as Connecting, a longer outage as Offline. Construct and <see cref="Start"/> it on the UI thread;
/// later writes are posted there.
/// </summary>
public sealed class ConnectionChipFeed : IDisposable
{
    /// <summary>How often the connection is read.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1); // not motion: how often the connection state is read

    /// <summary>How long a connection that is down (never up yet, or lost) reads as Connecting before it reads as Offline.</summary>
    public static readonly TimeSpan RetryGrace = TimeSpan.FromSeconds(10); // not motion: the quick-retry window of the connection chip

    private readonly StatusBarModel _model;
    private readonly Func<ConnectionReading> _read;
    private readonly TimeProvider _time;
    private readonly Action<Action> _post;
    private readonly Lock _gate = new();
    private DateTimeOffset? _lastLive;
    private DateTimeOffset? _started;
    private (ConnectionState State, TimeSpan? Age)? _written;
    private ITimer? _timer;

    /// <param name="model">The status bar model the chip shows.</param>
    /// <param name="read">Reads the connection; called on a timer thread, so it must be cheap and thread safe.</param>
    /// <param name="time">The clock and timer; the system's when omitted.</param>
    /// <param name="post">Runs a model write on the UI thread; the Avalonia dispatcher when omitted.</param>
    public ConnectionChipFeed(StatusBarModel model, Func<ConnectionReading> read, TimeProvider? time = null, Action<Action>? post = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(read);
        _model = model;
        _read = read;
        _time = time ?? TimeProvider.System;
        _post = post ?? (action => Dispatcher.UIThread.Post(action));
    }

    /// <summary>
    /// What the chip says for a reading. Update required wins; an open connection is live; a connection down for less than
    /// <see cref="RetryGrace"/> (since its last live moment, or since the start when it was never live) that has not stopped for good is
    /// connecting; otherwise it is offline, with the data as old as the last live moment when there was one, cut down to the unit the
    /// chip shows (<see cref="StatusBarModel.ShownAge"/>, never below zero).
    /// </summary>
    /// <param name="reading">The connection now.</param>
    /// <param name="lastLive">The last moment it was open, or null when it never was.</param>
    /// <param name="started">When the feed started reading.</param>
    /// <param name="now">The reading's time.</param>
    public static (ConnectionState State, TimeSpan? CacheAge) Map(ConnectionReading reading, DateTimeOffset? lastLive, DateTimeOffset started, DateTimeOffset now)
    {
        if (reading.UpdateRequired)
        {
            return (ConnectionState.UpdateRequired, null);
        }

        if (reading.Connected)
        {
            return (ConnectionState.Live, null);
        }

        // A wall clock set back gives a negative span; that reads as past the grace, so a clock change cannot hide an outage.
        TimeSpan down = now - (lastLive ?? started);
        if (!reading.Stopped && down >= TimeSpan.Zero && down < RetryGrace)
        {
            return (ConnectionState.Connecting, null);
        }

        return lastLive is null
            ? (ConnectionState.Offline, null)
            : (ConnectionState.Offline, StatusBarModel.ShownAge(down));
    }

    /// <summary>Writes the chip from the connection now, on the calling (UI) thread, and starts reading it every <see cref="PollInterval"/>.</summary>
    public void Start()
    {
        if (Next() is { } now)
        {
            Write(now);
        }

        _timer ??= _time.CreateTimer(_ => Update(), null, PollInterval, PollInterval);
    }

    /// <summary>Reads the connection and posts a write when what the chip says has changed. Safe from any thread.</summary>
    public void Update()
    {
        if (Next() is { } changed)
        {
            _post(() => Write(changed));
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }

    // The chip's next value, or null when it says the same as the last write.
    private (ConnectionState State, TimeSpan? Age)? Next()
    {
        ConnectionReading reading = _read();
        DateTimeOffset now = _time.GetUtcNow();
        lock (_gate)
        {
            _started ??= now;
            if (reading.Connected)
            {
                _lastLive = now;
            }

            (ConnectionState State, TimeSpan? Age) next = Map(reading, _lastLive, _started.Value, now);
            if (_written == next)
            {
                return null;
            }

            _written = next;
            return next;
        }
    }

    private void Write((ConnectionState State, TimeSpan? Age) value)
    {
        _model.CacheAge = value.Age;
        _model.Connection = value.State;
    }
}
