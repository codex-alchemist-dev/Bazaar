using System.IO.Pipelines;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Bazaar.Server.Mail.BuiltIn.Imap;
using Bazaar.Server.Mail.BuiltIn.Limits;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Mail.BuiltIn.Tests.Support;

/// <summary>One end of an in-memory duplex connection built from two pipes.</summary>
internal sealed class PipeDuplexStream(PipeReader reader, PipeWriter writer) : Stream
{
    private readonly Stream _in = reader.AsStream();
    private readonly Stream _out = writer.AsStream();

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _in.ReadAsync(buffer, cancellationToken);

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => _out.WriteAsync(buffer, cancellationToken);

    public override Task FlushAsync(CancellationToken cancellationToken) => _out.FlushAsync(cancellationToken);

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>Ends this side's output: the other side sees end of stream.</summary>
    public void CompleteOutput() => writer.Complete();
}

/// <summary>A text client for an IMAP connection (a stream), with line and literal reading and a timeout on everything.</summary>
internal sealed class ImapTestClient(Stream stream)
{
    private static readonly Regex _literal = new(@"\{(\d+)\}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private readonly byte[] _one = new byte[1];

    public async Task SendLineAsync(string line) => await SendBytesAsync(Encoding.UTF8.GetBytes(line + "\r\n"));

    public async Task SendBytesAsync(byte[] bytes)
    {
        try
        {
            await stream.WriteAsync(bytes);
            await stream.FlushAsync();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The server closed first.
        }
    }

    /// <summary>One line without its CRLF, or null at end of stream or on timeout.</summary>
    public async Task<string?> ReadLineAsync(int milliseconds = 5000)
    {
        using var cts = new CancellationTokenSource(milliseconds);
        var bytes = new List<byte>();
        try
        {
            while (true)
            {
                if (await stream.ReadAsync(_one, cts.Token) == 0)
                {
                    return bytes.Count == 0 ? null : Encoding.UTF8.GetString([.. bytes]);
                }

                if (_one[0] == (byte)'\n')
                {
                    var text = Encoding.UTF8.GetString([.. bytes]);
                    return text.EndsWith('\r') ? text[..^1] : text;
                }

                bytes.Add(_one[0]);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads lines up to and including the tagged completion of <paramref name="tag"/>. A line that ends with a literal marker is
    /// followed by its bytes, added as one entry <c>&lt;literal&gt;text</c>. Stops early (without a tagged line) if the server closes.
    /// </summary>
    public async Task<List<string>> ReadUntilTaggedAsync(string tag, int milliseconds = 5000)
    {
        var lines = new List<string>();
        while (true)
        {
            var line = await ReadLineAsync(milliseconds);
            if (line is null)
            {
                lines.Add("<closed>");
                return lines;
            }

            lines.Add(line);
            if (line.StartsWith(tag + " ", StringComparison.Ordinal))
            {
                return lines;
            }

            if (_literal.Match(line) is { Success: true } m)
            {
                var data = new byte[int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)];
                var filled = 0;
                using var cts = new CancellationTokenSource(milliseconds);
                while (filled < data.Length)
                {
                    var read = await stream.ReadAsync(data.AsMemory(filled), cts.Token);
                    if (read == 0)
                    {
                        lines.Add("<closed>");
                        return lines;
                    }

                    filled += read;
                }

                lines.Add("<literal>" + Encoding.UTF8.GetString(data));
            }
        }
    }

    public async Task<List<string>> CommandAsync(string tag, string text, int milliseconds = 5000)
    {
        await SendLineAsync(tag + " " + text);
        return await ReadUntilTaggedAsync(tag, milliseconds);
    }

    /// <summary>True when the server closed the connection within the time (end of stream or a read error).</summary>
    public async Task<bool> IsClosedAsync(int milliseconds = 5000)
    {
        using var cts = new CancellationTokenSource(milliseconds);
        var buffer = new byte[1024];
        try
        {
            while (true)
            {
                if (await stream.ReadAsync(buffer, cts.Token) == 0)
                {
                    return true;
                }
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            return true;
        }
    }
}

/// <summary>
/// One IMAP session over in-memory pipes with in-memory collaborators. The session trusts the <c>tls</c> flag, so most tests skip the
/// handshake; the listener tests use real TLS.
/// </summary>
internal sealed class SessionHarness : IAsyncDisposable
{
    public const string Domain = "bazaar.test";

    private readonly PipeDuplexStream _serverSide;
    private readonly PipeDuplexStream _clientSide;
    private readonly CancellationTokenSource _stop = new();
    private Task _run = Task.CompletedTask;

    public SessionHarness(ImapListenerOptions? options = null, bool tls = true, IPAddress? remote = null, IImapMessageStructureReader? structureReader = null, IImapMessagePartReader? partReader = null)
    {
        var toServer = new Pipe();
        var toClient = new Pipe();
        _serverSide = new PipeDuplexStream(toServer.Reader, toClient.Writer);
        _clientSide = new PipeDuplexStream(toClient.Reader, toServer.Writer);
        Options = options ?? DefaultOptions();
        Gate = new ConnectionGate(Options.GlobalConnections, Options.ConnectionsPerIp);
        Limiter = new AuthFailureLimiter(Options.AuthFailuresPerIpPerHour, TimeSpan.FromHours(1), Clock);
        Remote = remote ?? IPAddress.Parse("203.0.113.9");
        Services = new ImapServices(Store, Read, Authenticator, Gate, Limiter, NullLogger.Instance, structureReader, partReader);
        Session = new ImapSession(_serverSide, tls, Options, Services, Remote);
        Client = new ImapTestClient(_clientSide);
        Store.Add(Domain, "alice");
        Store.Add(Domain, "bob");
    }

    public InMemoryMailboxStore Store { get; } = new();

    public InMemoryReadStore Read { get; } = new();

    public InMemoryMailboxAuthenticator Authenticator { get; } = new();

    public FakeTimeProvider Clock { get; } = new();

    public ImapListenerOptions Options { get; }

    public ConnectionGate Gate { get; }

    public AuthFailureLimiter Limiter { get; }

    public IPAddress Remote { get; }

    public ImapServices Services { get; }

    public ImapSession Session { get; }

    public ImapTestClient Client { get; }

    /// <summary>The task of <see cref="ImapSession.RunAsync"/>. A fault would show here (it must never).</summary>
    public Task Run => _run;

    public static ImapListenerOptions DefaultOptions() => ImapListenerOptions.Create(IPAddress.Loopback, 0);

    public Guid AliceId => Store.IdOf(Domain, "alice");

    public Guid BobId => Store.IdOf(Domain, "bob");

    /// <summary>Starts the session and reads the greeting.</summary>
    public async Task<string> StartAsync()
    {
        _run = RunAndCloseAsync();
        return await Client.ReadLineAsync() ?? "<none>";
    }

    private async Task RunAndCloseAsync()
    {
        try
        {
            await Session.RunAsync(_stop.Token);
        }
        finally
        {
            // The listener closes the socket when a session ends; here the server's output ends so the client sees it.
            _serverSide.CompleteOutput();
        }
    }

    /// <summary>Issues an app password for a mailbox.</summary>
    public async Task<string> SecretAsync(string local)
    {
        var issued = await Authenticator.IssueAsync(new MailboxRef(Domain, local), "test", CancellationToken.None);
        return issued.Secret;
    }

    /// <summary>Starts, logs in as the mailbox and returns once the OK arrived.</summary>
    public async Task LoginAsync(string local = "alice", string tag = "L")
    {
        await StartAsync();
        var secret = await SecretAsync(local);
        var reply = await Client.CommandAsync(tag, $"LOGIN {local}@{Domain} {secret}");
        Assert.StartsWith(tag + " OK", reply[^1], StringComparison.Ordinal);
    }

    public async Task<List<string>> CommandAsync(string tag, string text, int milliseconds = 5000) =>
        await Client.CommandAsync(tag, text, milliseconds);

    /// <summary>Closes the client side and waits for the session to end. Fails the test if it does not, or if it faulted.</summary>
    public async Task FinishAsync()
    {
        _clientSide.CompleteOutput();
        await _run.WaitAsync(TimeSpan.FromSeconds(10));
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        try
        {
            await _run.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            // Cancelled on purpose.
        }

        _stop.Dispose();
    }
}

/// <summary>A started IMAP listener on loopback with real TLS and in-memory collaborators.</summary>
internal sealed class ImapListenerHarness : IAsyncDisposable
{
    private readonly ImapListener _listener;
    private readonly System.Security.Cryptography.X509Certificates.X509Certificate2 _certificate = TestCertificate.Create();

    public ImapListenerHarness(Func<ImapListenerOptions>? options = null, IImapMessageStructureReader? structureReader = null, IImapMessagePartReader? partReader = null)
    {
        Store.Add(SessionHarness.Domain, "alice");
        Store.Add(SessionHarness.Domain, "bob");
        Options = (options ?? SessionHarness.DefaultOptions)();
        Gate = new ConnectionGate(Options.GlobalConnections, Options.ConnectionsPerIp);
        Limiter = new AuthFailureLimiter(Options.AuthFailuresPerIpPerHour, TimeSpan.FromHours(1), Clock);
        _listener = new ImapListener(Options, _certificate, new ImapServices(Store, Read, Authenticator, Gate, Limiter, NullLogger.Instance, structureReader, partReader));
        _listener.Start();
    }

    public InMemoryMailboxStore Store { get; } = new();

    public InMemoryReadStore Read { get; } = new();

    public InMemoryMailboxAuthenticator Authenticator { get; } = new();

    public FakeTimeProvider Clock { get; } = new();

    public ImapListenerOptions Options { get; }

    public ConnectionGate Gate { get; }

    public AuthFailureLimiter Limiter { get; }

    public int Port => _listener.LocalEndPoint.Port;

    public Guid AliceId => Store.IdOf(SessionHarness.Domain, "alice");

    public async Task<string> SecretAsync(string local)
    {
        var issued = await Authenticator.IssueAsync(new MailboxRef(SessionHarness.Domain, local), "test", CancellationToken.None);
        return issued.Secret;
    }

    /// <summary>Connects with TLS (the test certificate is accepted) and returns a client plus the raw TCP client to dispose.</summary>
    public async Task<(ImapTestClient Client, SslStream Stream, TcpClient Tcp)> ConnectTlsAsync()
    {
        var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, Port);
#pragma warning disable CA5359 // Loopback test with a throwaway self-signed certificate.
        var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false, (_, _, _, _) => true);
#pragma warning restore CA5359
        await ssl.AuthenticateAsClientAsync("localhost");
        return (new ImapTestClient(ssl), ssl, tcp);
    }

    public async ValueTask DisposeAsync()
    {
        await _listener.DisposeAsync();
        _certificate.Dispose();
    }
}
