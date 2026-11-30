using System.IO.Pipelines;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Bazaar.Server.Mail.BuiltIn.Limits;
using SmtpServer.IO;

namespace Bazaar.Server.Mail.BuiltIn.Net;

/// <summary>
/// One accepted connection as the SMTP engine sees it. Reads go through <see cref="LimitedStream"/> (line cap, idle cap). STARTTLS
/// builds a fresh reader over the TLS stream and drops the old one, so any plaintext the client pipelined behind the STARTTLS line
/// is discarded and never runs as a command (the STARTTLS injection class of bugs). Disposing frees the connection slot.
/// </summary>
internal sealed class GuardedDuplexPipe : ISecurableDuplexPipe
{
    private readonly Socket _socket;
    private readonly NetworkStream _network;
    private readonly ConnectionGate.Lease _lease;
    private readonly int _maxLine;
    private readonly TimeSpan _idle;
    private Stream _stream;
    private PipeReader _input;
    private PipeWriter _output;
    private SslStream? _ssl;
    private int _disposed;

    public GuardedDuplexPipe(Socket socket, ConnectionGate.Lease lease, int maxLine, TimeSpan idle)
    {
        _socket = socket;
        _lease = lease;
        _maxLine = maxLine;
        _idle = idle;
        _network = new NetworkStream(socket, ownsSocket: false);
        _stream = new LimitedStream(_network, maxLine, idle);
        _input = PipeReader.Create(_stream, new StreamPipeReaderOptions(leaveOpen: true));
        _output = PipeWriter.Create(_stream, new StreamPipeWriterOptions(leaveOpen: true));
        Remote = ((IPEndPoint)socket.RemoteEndPoint!).Address;
    }

    /// <summary>The client address.</summary>
    public IPAddress Remote { get; }

    public PipeReader Input => _input;

    public PipeWriter Output => _output;

    public bool IsSecure => _ssl is not null;

    public SslProtocols SslProtocol => _ssl?.SslProtocol ?? SslProtocols.None;

    public async Task UpgradeAsync(X509Certificate certificate, SslProtocols protocols, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        await _input.CompleteAsync().ConfigureAwait(false);
        await _output.CompleteAsync().ConfigureAwait(false);

        var ssl = new SslStream(_network, leaveInnerStreamOpen: true);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_idle);
        await ssl.AuthenticateAsServerAsync(
            new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate,
                EnabledSslProtocols = protocols == SslProtocols.None ? SslProtocols.Tls12 | SslProtocols.Tls13 : protocols,
                ClientCertificateRequired = false,
            },
            timeout.Token).ConfigureAwait(false);

        _ssl = ssl;
        _stream = new LimitedStream(ssl, _maxLine, _idle);
        _input = PipeReader.Create(_stream, new StreamPipeReaderOptions(leaveOpen: true));
        _output = PipeWriter.Create(_stream, new StreamPipeWriterOptions(leaveOpen: true));
    }

    /// <summary>Closes the connection now. The engine sees the read fail and ends the session.</summary>
    public void Abort()
    {
        try
        {
            _socket.Close();
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // Already closed.
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _ssl?.Dispose();
            _network.Dispose();
            _socket.Dispose();
        }
        finally
        {
            _lease.Dispose();
        }
    }
}
