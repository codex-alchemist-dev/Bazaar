using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Bazaar.Server.Providers;
using Cdax.Core;

namespace Bazaar.Server.SleepWake.ActivationProxy;

/// <summary>
/// The managed loopback relay (doc 75 section 5.4, <see cref="ActivationMode.Relay"/>). A <see cref="TcpListener"/> on the service's
/// public loopback address. A connection that arrives while the service is not running calls
/// <see cref="ISleepCoordinator.EnsureAwakeAsync"/> as <c>service:activation-proxy</c> (<see cref="WakeReason.Request"/>), then bytes
/// are relayed both ways to the target address. Later connections relay at once. The connection is held while the service wakes,
/// bounded by the wake timeout, and closed if the wake fails or times out. No OS API, no third-party dependency. Loopback only for
/// both addresses: a floor, not a setting. Every connection and every chunk is activity, so a busy relay is never idle.
/// </summary>
public sealed class RelayActivationProvider : IActivationProvider, IAsyncDisposable
{
    /// <summary>The principal a relay-triggered wake is attributed to.</summary>
    public static Principal Actor { get; } = Principal.Service("activation-proxy");

    private readonly Func<ISleepCoordinator> _coordinator;
    private readonly Func<ISleepStateReader> _states;
    private readonly Func<IActivityReporter?> _activityFactory;
    private IActivityReporter? _activity => _activityFactory();
    private readonly TimeProvider _clock;
    private readonly TimeSpan _wakeTimeout;
    private readonly ConcurrentDictionary<string, Listener> _listeners = new(StringComparer.Ordinal);
    private int _disposed;

    /// <summary>
    /// Creates the relay. The coordinator, reader and activity reporter are passed as factories because the coordinator is the reporter and itself receives this provider,
    /// and the two must not construct each other.
    /// </summary>
    public RelayActivationProvider(
        Func<ISleepCoordinator> coordinator, Func<ISleepStateReader> states, Func<IActivityReporter?> activity, TimeProvider clock, TimeSpan wakeTimeout)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _states = states ?? throw new ArgumentNullException(nameof(states));
        _activityFactory = activity ?? throw new ArgumentNullException(nameof(activity));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _wakeTimeout = wakeTimeout > TimeSpan.Zero ? wakeTimeout : throw new ArgumentOutOfRangeException(nameof(wakeTimeout));
    }

    /// <inheritdoc />
    public ActivationMode Mode => ActivationMode.Relay;

    /// <summary>The bound address of a service's listener (the real port when the spec asked for port 0), or null.</summary>
    public IPEndPoint? LocalEndpoint(string serviceId) => _listeners.TryGetValue(serviceId, out var l) ? l.LocalEndpoint : null;

    /// <summary>Open relayed connections for a service.</summary>
    public int OpenConnections(string serviceId) => _listeners.TryGetValue(serviceId, out var l) ? l.Open : 0;

    /// <inheritdoc />
    public ValueTask<ProviderStatus> ProbeAsync(CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return ValueTask.FromResult(new ProviderStatus("activation-relay", false, [], "the relay was shut down"));
        }

        var broken = _listeners.Values.FirstOrDefault(l => l.AcceptLoop.IsFaulted || l.AcceptLoop.IsCompleted);
        return ValueTask.FromResult(broken is null
            ? new ProviderStatus("activation-relay", true, ["loopback"], null)
            : new ProviderStatus("activation-relay", false, [], $"the listener for '{broken.ServiceId}' stopped"));
    }

    /// <inheritdoc />
    public async ValueTask InstallAsync(ActivationSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var listen = ParseLoopback(spec.ListenAddress, "listen");
        var target = ParseLoopback(spec.TargetAddress, "target");
        if (string.IsNullOrWhiteSpace(spec.ServiceId))
        {
            throw new ArgumentException("A service id is required.", nameof(spec));
        }

        await RemoveAsync(spec.ServiceId, ct).ConfigureAwait(false);
        var tcp = new TcpListener(listen);
        tcp.Start();
        var entry = new Listener(spec.ServiceId, tcp, target);
        entry.AcceptLoop = Task.Run(() => AcceptAsync(entry), CancellationToken.None);
        _listeners[spec.ServiceId] = entry;
    }

    /// <inheritdoc />
    public async ValueTask RemoveAsync(string serviceId, CancellationToken ct)
    {
        if (_listeners.TryRemove(serviceId, out var entry))
        {
            await entry.StopAsync().ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (var id in _listeners.Keys.ToList())
        {
            await RemoveAsync(id, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Accepts only a loopback address: <c>127.0.0.1:port</c>, <c>[::1]:port</c> or <c>localhost:port</c>. Port 0 asks the OS for a free one.</summary>
    internal static IPEndPoint ParseLoopback(string address, string role)
    {
        var colon = address?.LastIndexOf(':') ?? -1;
        if (colon <= 0 || !int.TryParse(address![(colon + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port) || port is < 0 or > 65535)
        {
            throw new ArgumentException($"The {role} address must be host:port.", nameof(address));
        }

        var host = address[..colon].Trim('[', ']');
        var ip = string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            ? IPAddress.Loopback
            : IPAddress.TryParse(host, out var parsed) ? parsed : null;
        return ip is not null && IPAddress.IsLoopback(ip)
            ? new IPEndPoint(ip, port)
            : throw new ArgumentException($"The {role} address must be loopback; the relay never binds or dials wider (doc 75 section 5.4).", nameof(address));
    }

    private async Task AcceptAsync(Listener entry)
    {
        while (!entry.Stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await entry.Tcp.AcceptTcpClientAsync(entry.Stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            entry.Track(HandleAsync(client, entry));
        }
    }

    private async Task HandleAsync(TcpClient client, Listener entry)
    {
        Interlocked.Increment(ref entry.OpenCount);
        using (client)
        using (var target = new TcpClient())
        {
            try
            {
                _activity?.Touch(entry.ServiceId, ActivityKind.Request);
                var ct = entry.Stop.Token;
                var state = _states().Status(entry.ServiceId).State;
                if (state is not (SleepState.Running or SleepState.NeverSleeps))
                {
                    // The connection waits here while the service wakes, bounded by the wake timeout on the injected clock.
                    using var deadline = new CancellationTokenSource(_wakeTimeout, _clock);
                    using var wake = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
                    await _coordinator().EnsureAwakeAsync(entry.ServiceId, WakeReason.Request, Actor, wake.Token).ConfigureAwait(false);
                }

                await target.ConnectAsync(entry.Target, ct).ConfigureAwait(false);
                await RelayAsync(client.GetStream(), target.GetStream(), entry, ct).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A wake that failed or timed out, a target that is not there, or a peer that went away: the connection closes.
            }
            finally
            {
                Interlocked.Decrement(ref entry.OpenCount);
                _activity?.Touch(entry.ServiceId, ActivityKind.Request);
            }
        }
    }

    private async Task RelayAsync(NetworkStream client, NetworkStream target, Listener entry, CancellationToken ct)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var up = PumpAsync(client, target, entry, both.Token);
        var down = PumpAsync(target, client, entry, both.Token);
        await Task.WhenAny(up, down).ConfigureAwait(false);
        await both.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(up, down).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Either side closing ends the pair.
        }
    }

    private async Task PumpAsync(Stream from, Stream to, Listener entry, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await from.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            _activity?.Touch(entry.ServiceId, ActivityKind.Request);
            await to.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }
    }

    private sealed class Listener(string serviceId, TcpListener tcp, IPEndPoint target)
    {
        private readonly ConcurrentDictionary<Task, byte> _handlers = new();
        public int OpenCount;

        public string ServiceId { get; } = serviceId;

        public TcpListener Tcp { get; } = tcp;

        public IPEndPoint Target { get; } = target;

        public CancellationTokenSource Stop { get; } = new();

        public Task AcceptLoop { get; set; } = Task.CompletedTask;

        public int Open => Volatile.Read(ref OpenCount);

        public IPEndPoint LocalEndpoint => (IPEndPoint)Tcp.LocalEndpoint;

        public void Track(Task handler)
        {
            _handlers[handler] = 0;
            _ = handler.ContinueWith(t => _handlers.TryRemove(t, out _), TaskScheduler.Default);
        }

        public async Task StopAsync()
        {
            await Stop.CancelAsync().ConfigureAwait(false);
            Tcp.Stop();
            try
            {
                await Task.WhenAll([AcceptLoop, .. _handlers.Keys]).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Handlers swallow their own failures; this only waits for them to finish.
            }

            Stop.Dispose();
        }
    }
}
