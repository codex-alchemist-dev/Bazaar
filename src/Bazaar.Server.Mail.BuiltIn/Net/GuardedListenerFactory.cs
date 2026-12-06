using System.Net;
using System.Net.Sockets;
using System.Text;
using Bazaar.Server.Mail.BuiltIn.Limits;
using Microsoft.Extensions.Logging;
using SmtpServer;
using SmtpServer.IO;
using SmtpServer.Net;

namespace Bazaar.Server.Mail.BuiltIn.Net;

/// <summary>
/// The module's own listener seam. It owns the TCP accept loop, so the caps are enforced before the SMTP engine sees a byte: the global
/// and per-address connection caps refuse with 421, and each accepted connection is wrapped in a <see cref="GuardedDuplexPipe"/>.
/// The engine only ever receives connections that passed. Replacing the SMTP library means replacing the code behind this seam.
/// </summary>
internal sealed class GuardedListenerFactory(
    string bind,
    int port,
    ConnectionGate gate,
    int maxLine,
    TimeSpan idle,
    ILogger logger) : IEndpointListenerFactory
{
    /// <summary>Property key on the session context: the <see cref="GuardedDuplexPipe"/> of the connection.</summary>
    public const string PipeKey = "bazaar.mail.pipe";

    /// <summary>Property key on the session context: the client <see cref="IPAddress"/>.</summary>
    public const string RemoteKey = "bazaar.mail.remote";

    private static readonly byte[] _busy = Encoding.ASCII.GetBytes("421 4.3.2 Too many connections, try again later\r\n");

    private TcpListener? _listener;

    /// <summary>The bound endpoint once the engine created the listener (port 0 resolves to the real port here).</summary>
    public IPEndPoint? LocalEndPoint { get; private set; }

    public IEndpointListener CreateListener(IEndpointDefinition endpointDefinition)
    {
        var listener = new TcpListener(IPAddress.Parse(bind), port);
        listener.Start();
        _listener = listener;
        LocalEndPoint = (IPEndPoint)listener.LocalEndpoint;
        return new Listener(this, listener);
    }

    /// <summary>Stops accepting. Open connections end with their sessions.</summary>
    public void Stop()
    {
        try
        {
            _listener?.Stop();
        }
        catch (SocketException)
        {
            // Already stopped.
        }
    }

    private async Task<GuardedDuplexPipe> AcceptAsync(TcpListener listener, ISessionContext context, CancellationToken ct)
    {
        while (true)
        {
            var socket = await listener.AcceptSocketAsync(ct).ConfigureAwait(false);
            var remote = socket.RemoteEndPoint as IPEndPoint;
            if (remote is null)
            {
                socket.Dispose();
                continue;
            }

            var lease = gate.TryAcquire(remote.Address);
            if (lease is null)
            {
                logger.ConnectionRefused(remote.Address);
                _ = RefuseAsync(socket);
                continue;
            }

            socket.NoDelay = true;
            var pipe = new GuardedDuplexPipe(socket, lease, maxLine, idle);
            context.Properties[PipeKey] = pipe;
            context.Properties[RemoteKey] = remote.Address;
            return pipe;
        }
    }

    private static async Task RefuseAsync(Socket socket)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await socket.SendAsync(_busy, SocketFlags.None, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The peer is gone or slow; it is closed either way.
        }
        finally
        {
            socket.Dispose();
        }
    }

    private sealed class Listener(GuardedListenerFactory owner, TcpListener listener) : IEndpointListener
    {
        public async Task<ISecurableDuplexPipe> GetPipeAsync(ISessionContext context, CancellationToken cancellationToken) =>
            await owner.AcceptAsync(listener, context, cancellationToken).ConfigureAwait(false);

        public void Dispose() => owner.Stop();
    }
}
