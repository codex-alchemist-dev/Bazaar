using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Bazaar.Load.Tests.Mail;

/// <summary>How the fake mail server treats a connection.</summary>
public enum MailServerMode
{
    /// <summary>A working SMTP responder that accepts every message.</summary>
    Healthy,

    /// <summary>Accepts the TCP connection and closes it at once.</summary>
    DropOnAccept,

    /// <summary>Sends the greeting and then closes the connection.</summary>
    DropAfterGreeting,

    /// <summary>Accepts the connection and never sends a byte.</summary>
    Stall,

    /// <summary>Works until the message body starts, then closes the connection.</summary>
    DropMidData,
}

/// <summary>
/// A loopback SMTP responder (and an IMAP greeting) that can be told to misbehave per connection. The mode can change while it
/// runs, so a test can break the server and then bring it back. Not a real server: just enough for MailKit to send one message.
/// </summary>
public sealed class FakeMailServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentBag<Task> _connections = [];
    private readonly ConcurrentDictionary<string, int> _delivered = new(StringComparer.Ordinal);
    private int _accepted;
    private int _openNow;
    private int _mode;
    private Task? _accept;

    /// <summary>The loopback port.</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Connections accepted so far.</summary>
    public int Accepted => Volatile.Read(ref _accepted);

    /// <summary>Connections open right now.</summary>
    public int OpenNow => Volatile.Read(ref _openNow);

    /// <summary>Messages fully received, by Message-ID header (a repeat means a duplicate send).</summary>
    public IReadOnlyDictionary<string, int> Delivered => _delivered;

    /// <summary>The mode applied to new connections.</summary>
    public MailServerMode Mode
    {
        get => (MailServerMode)Volatile.Read(ref _mode);
        set => Volatile.Write(ref _mode, (int)value);
    }

    /// <summary>Starts listening.</summary>
    public static FakeMailServer Start(MailServerMode mode)
    {
        var server = new FakeMailServer { Mode = mode };
        server._listener.Start(backlog: 1024);
        server._accept = Task.Run(server.AcceptLoopAsync);
        return server;
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                Interlocked.Increment(ref _accepted);
                _connections.Add(Task.Run(() => ServeAsync(client, Mode)));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
        {
        }
    }

    private async Task ServeAsync(TcpClient client, MailServerMode mode)
    {
        Interlocked.Increment(ref _openNow);
        using (client)
        {
            try
            {
                if (mode == MailServerMode.DropOnAccept)
                    return;
                var stream = client.GetStream();
                if (mode == MailServerMode.Stall)
                {
                    // Never answers, but reads, so a client that gives up and closes is noticed.
                    var sink = new byte[1024];
                    while (await stream.ReadAsync(sink, _stop.Token) > 0)
                    {
                    }

                    return;
                }

                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
                await writer.WriteLineAsync("220 fake.test ESMTP ready");
                if (mode == MailServerMode.DropAfterGreeting)
                    return;

                while (await reader.ReadLineAsync(_stop.Token) is { } line)
                {
                    var verb = line.Length >= 4 ? line[..4].ToUpperInvariant() : line.ToUpperInvariant();
                    switch (verb)
                    {
                        case "EHLO" or "HELO":
                            await writer.WriteAsync("250-fake.test\r\n250-AUTH PLAIN LOGIN\r\n250 8BITMIME\r\n");
                            break;
                        case "AUTH":
                            await writer.WriteLineAsync("235 2.7.0 ok");
                            break;
                        case "MAIL" or "RCPT" or "RSET" or "NOOP":
                            await writer.WriteLineAsync("250 ok");
                            break;
                        case "DATA":
                            await writer.WriteLineAsync("354 go ahead");
                            if (mode == MailServerMode.DropMidData)
                                return;
                            var body = new StringBuilder();
                            while (await reader.ReadLineAsync(_stop.Token) is { } data && data != ".")
                                body.AppendLine(data);
                            var id = body.ToString().Split('\n').FirstOrDefault(l => l.StartsWith("Message-ID:", StringComparison.OrdinalIgnoreCase))?.Trim() ?? "no-id";
                            _delivered.AddOrUpdate(id, 1, (_, n) => n + 1);
                            await writer.WriteLineAsync("250 2.0.0 queued");
                            break;
                        case "QUIT":
                            await writer.WriteLineAsync("221 bye");
                            return;
                        default:
                            await writer.WriteLineAsync("502 not implemented");
                            break;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
            {
            }
            finally
            {
                Interlocked.Decrement(ref _openNow);
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        if (_accept is not null)
            await _accept;
        await Task.WhenAll(_connections).WaitAsync(TimeSpan.FromSeconds(5));
        _stop.Dispose();
    }
}
