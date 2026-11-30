using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Bazaar.Server.Mail.BuiltIn.Limits;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Mail.BuiltIn.Imap;

/// <summary>
/// The IMAP listener (port 993): implicit TLS only. The accept loop applies the connection caps before anything is read or written,
/// and a connection that fails the TLS handshake is closed without a single plaintext byte, so there is no way to send a command
/// (or a login) before TLS. The certificate is required: there is no plaintext mode.
/// </summary>
internal sealed class ImapListener : IAsyncDisposable
{
    private static readonly TimeSpan _handshakeTimeout = TimeSpan.FromSeconds(10);

    private readonly ImapListenerOptions _options;
    private readonly X509Certificate _certificate;
    private readonly ImapServices _services;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<Task, byte> _sessions = new();
    private Task? _accepting;

    public ImapListener(ImapListenerOptions options, X509Certificate certificate, ImapServices services)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(services);
        _options = options;
        _certificate = certificate;
        _services = services;
        _listener = new TcpListener(options.Address, options.Port);
    }

    /// <summary>The bound endpoint. Valid once <see cref="Start"/> returned; port 0 resolves to the real port.</summary>
    public IPEndPoint LocalEndPoint => (IPEndPoint)_listener.LocalEndpoint;

    /// <summary>Binds and starts accepting.</summary>
    public void Start()
    {
        _listener.Start();
        _accepting = Task.Run(AcceptLoopAsync);
        _services.Logger.ImapListenerStarted(LocalEndPoint);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket socket;
            try
            {
                socket = await _listener.AcceptSocketAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                if (_stop.IsCancellationRequested)
                {
                    return;
                }

                // A transient accept failure (for example out of handles): wait a moment instead of spinning.
                await Task.Delay(50).ConfigureAwait(false);
                continue;
            }

            if (socket.RemoteEndPoint is not IPEndPoint remote)
            {
                socket.Dispose();
                continue;
            }

            var lease = _services.Gate.TryAcquire(remote.Address);
            if (lease is null)
            {
                // Over a cap: close with nothing sent. There is no plaintext to say "busy" in.
                _services.Logger.ConnectionRefused(remote.Address);
                socket.Dispose();
                continue;
            }

            socket.NoDelay = true;
            var task = ServeAsync(socket, remote.Address, lease);
            _sessions[task] = 0;
            _ = task.ContinueWith(t => _sessions.TryRemove(t, out _), TaskScheduler.Default);
        }
    }

    private async Task ServeAsync(Socket socket, IPAddress remote, ConnectionGate.Lease lease)
    {
        await using var network = new NetworkStream(socket, ownsSocket: true);
        using (lease)
        {
            SslStream ssl = new(network, leaveInnerStreamOpen: false);
            await using (ssl.ConfigureAwait(false))
            {
                try
                {
                    using var handshake = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    handshake.CancelAfter(_handshakeTimeout);
                    await ssl.AuthenticateAsServerAsync(
                        new SslServerAuthenticationOptions
                        {
                            ServerCertificate = _certificate,
                            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                            ClientCertificateRequired = false,
                        },
                        handshake.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or AuthenticationException or OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    // Not TLS, or the handshake stalled: closed with no reply.
                    var error = ex.GetType().Name;
                    _services.Logger.ImapHandshakeFailed(error);
                    return;
                }

                var session = new ImapSession(ssl, tlsEstablished: true, _options, _services, remote);
                await session.RunAsync(_stop.Token).ConfigureAwait(false);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        if (_accepting is not null)
        {
            await _accepting.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }

        try
        {
            await Task.WhenAll(_sessions.Keys).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            // Sessions that did not end in time are cut when their sockets are collected.
        }

        _stop.Dispose();
    }
}
