using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Bazaar.Server.Mail.BuiltIn.Limits;
using Bazaar.Server.Mail.BuiltIn.Smtp;
using Bazaar.Server.Mail.MimeKit;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Mail.BuiltIn.Tests.Support;

/// <summary>One started listener on a loopback port with in-memory collaborators.</summary>
internal sealed class ListenerHarness : IAsyncDisposable
{
    public const string Domain = "bazaar.test";

    private readonly BuiltInSmtpListener _listener;
    private readonly System.Security.Cryptography.X509Certificates.X509Certificate2 _certificate = TestCertificate.Create();

    private ListenerHarness(MailListenerRole role, Func<MailListenerRole, BuiltInListenerOptions> options, Action<ListenerHarness>? configure, bool withParser)
    {
        Store.Add(Domain, "alice");
        Store.Add(Domain, "bob");
        Store.Add("retired.test", "carol", builtInDomain: false);
        configure?.Invoke(this);
        Options = options(role);
        Gate = new ConnectionGate(Options.GlobalConnections, Options.ConnectionsPerIp);
        var services = new SmtpListenerServices(
            Store, Authenticator, Sink, Sink, withParser ? new MimeMailParser() : null,
            Gate,
            new AuthFailureLimiter(Options.AuthFailuresPerIpPerHour, TimeSpan.FromHours(1), Clock),
            Clock, NullLogger.Instance);
        _listener = new BuiltInSmtpListener(Options, _certificate, services);
    }

    public InMemoryMailboxStore Store { get; } = new();

    public InMemoryMailboxAuthenticator Authenticator { get; } = new();

    public RecordingSink Sink { get; } = new();

    public FakeTimeProvider Clock { get; } = new();

    public BuiltInListenerOptions Options { get; }

    public ConnectionGate Gate { get; }

    public int Port => _listener.LocalEndPoint.Port;

    public static async Task<ListenerHarness> StartAsync(
        MailListenerRole role,
        Func<MailListenerRole, BuiltInListenerOptions>? options = null,
        Action<ListenerHarness>? configure = null,
        bool withParser = true)
    {
        var harness = new ListenerHarness(role, options ?? DefaultOptions, configure, withParser);
        await harness._listener.StartAsync();
        return harness;
    }

    public static BuiltInListenerOptions DefaultOptions(MailListenerRole role) =>
        BuiltInListenerOptions.Create(role, IPAddress.Loopback, 0, 1024 * 1024);

    public async Task<RawClient> ConnectRawAsync()
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, Port);
        return new RawClient(client);
    }

    public async ValueTask DisposeAsync()
    {
        await _listener.DisposeAsync();
        _certificate.Dispose();
    }
}

/// <summary>A plain TCP client that speaks raw lines, for the cases a real client library would refuse to send.</summary>
internal sealed class RawClient(TcpClient client) : IDisposable
{
    private readonly byte[] _buffer = new byte[8192];
    private Stream _stream = client.GetStream();

    /// <summary>
    /// Reads a whole SMTP reply: until the last line is a final line (<c>nnn </c> and CRLF), the server closes, or the time passes.
    /// A closed connection is shown as <c>&lt;closed&gt;</c> at the end of the text.
    /// </summary>
    public async Task<string> ReadAsync(int milliseconds = 3000)
    {
        using var cts = new CancellationTokenSource(milliseconds);
        var text = new StringBuilder();
        try
        {
            while (true)
            {
                var read = await _stream.ReadAsync(_buffer, cts.Token);
                if (read == 0)
                {
                    text.Append("<closed>");
                    break;
                }

                text.Append(Encoding.ASCII.GetString(_buffer, 0, read));
                if (IsComplete(text.ToString()))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Nothing more arrived.
        }
        catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException)
        {
            text.Append("<closed>");
        }

        return text.ToString();
    }

    public async Task<string> SendAsync(string line, int milliseconds = 3000)
    {
        await WriteAsync(Encoding.ASCII.GetBytes(line));
        return await ReadAsync(milliseconds);
    }

    public async Task WriteAsync(byte[] bytes)
    {
        try
        {
            await _stream.WriteAsync(bytes);
            await _stream.FlushAsync();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The server closed first; the next read says so.
        }
    }

    /// <summary>Runs the TLS handshake on this connection (after a 220 reply to STARTTLS), accepting the test certificate.</summary>
    public async Task UpgradeToTlsAsync()
    {
#pragma warning disable CA5359 // Loopback test with a throwaway self-signed certificate.
        var ssl = new SslStream(_stream, leaveInnerStreamOpen: false, (_, _, _, _) => true);
#pragma warning restore CA5359
        await ssl.AuthenticateAsClientAsync("localhost");
        _stream = ssl;
    }

    /// <summary>True when the server closed the connection (a read returns 0 or fails) within the time.</summary>
    public async Task<bool> IsClosedAsync(int milliseconds = 4000)
    {
        using var cts = new CancellationTokenSource(milliseconds);
        try
        {
            while (true)
            {
                if (await _stream.ReadAsync(_buffer, cts.Token) == 0)
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException or ObjectDisposedException)
        {
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _stream.Dispose();
        client.Dispose();
    }

    private static bool IsComplete(string text)
    {
        if (!text.EndsWith("\r\n", StringComparison.Ordinal))
        {
            return false;
        }

        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var last = lines[^1];
        return last.Length >= 4 && char.IsDigit(last[0]) && char.IsDigit(last[1]) && char.IsDigit(last[2]) && last[3] == ' ';
    }
}
