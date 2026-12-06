using System.Net.Sockets;
using System.Text;
using Bazaar.Server.Mail.BuiltIn.Net;
using Bazaar.Server.Mail.BuiltIn.Tests.Support;

namespace Bazaar.Server.Mail.BuiltIn.Tests;

/// <summary>
/// Fuzz and property tests for the SMTP session handling the module wraps. Seeds are fixed, so a failure replays. The properties:
/// random bytes and random command sequences never crash the host (a clean session still works afterwards), never get a message
/// accepted for a non-local recipient or without login, never make the server send more than a small bounded amount, and every
/// connection slot is released.
/// </summary>
public class FuzzTests
{
    private static readonly string[] _verbs = ["EHLO", "HELO", "MAIL FROM:", "RCPT TO:", "DATA", "RSET", "NOOP", "QUIT", "STARTTLS", "AUTH PLAIN", "AUTH LOGIN", "VRFY", "EXPN", "HELP", "PROXY", "BDAT", "X-JUNK"];

    private static readonly string[] _localMailboxes = ["alice", "bob"];

    private static readonly string[] _args = ["", " c.example", " <a@elsewhere.example>", " <alice@bazaar.test>", " <nobody@bazaar.test>", " <x@other.example>", " <>", " <a@b@c>", " <\"quoted\"@bazaar.test>", " [127.0.0.1]", " SIZE=99999999999", " BODY=8BITMIME", " <alice@[10.0.0.1]>", " \0\0\0", " %s%n", " =?utf-8?B?AAAA?="];

    /// <summary>A random chunk: raw random bytes, or a line built from the SMTP vocabulary with random mutations.</summary>
    internal static byte[] Chunk(Random random)
    {
        switch (random.Next(4))
        {
            case 0:
                var raw = new byte[random.Next(1, 3000)];
                random.NextBytes(raw);
                return raw;
            case 1:
                return Encoding.ASCII.GetBytes(new string((char)random.Next('A', 'Z' + 1), random.Next(1, 4000)) + (random.Next(2) == 0 ? "\r\n" : string.Empty));
            default:
                var line = Encoding.ASCII.GetBytes(_verbs[random.Next(_verbs.Length)] + _args[random.Next(_args.Length)] + (random.Next(8) == 0 ? "\n" : "\r\n"));
                if (random.Next(3) == 0 && line.Length > 0)
                {
                    line[random.Next(line.Length)] = (byte)random.Next(256);
                }

                return line;
        }
    }

    private static async Task<long> RunSessionAsync(ListenerHarness harness, int seed)
    {
        var random = new Random(seed);
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(System.Net.IPAddress.Loopback, harness.Port);
        var stream = tcp.GetStream();
        var received = 0L;
        var buffer = new byte[4096];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));

        async Task DrainAsync()
        {
            while (stream.DataAvailable)
            {
                received += await stream.ReadAsync(buffer, cts.Token);
            }
        }

        try
        {
            for (var i = 0; i < random.Next(1, 40); i++)
            {
                await stream.WriteAsync(Chunk(random), cts.Token);
                await DrainAsync();
            }

            tcp.Client.Shutdown(SocketShutdown.Send);
            int read;
            while ((read = await stream.ReadAsync(buffer, cts.Token)) > 0)
            {
                received += read;
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The server closed on us, which is its right.
        }

        return received;
    }

    private static async Task AssertStillServesAsync(ListenerHarness harness)
    {
        using var raw = await harness.ConnectRawAsync();
        Assert.StartsWith("220", await raw.ReadAsync(), StringComparison.Ordinal);
        Assert.StartsWith("250", await raw.SendAsync("EHLO clean.example\r\n"), StringComparison.Ordinal);
        Assert.StartsWith("221", await raw.SendAsync("QUIT\r\n"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(MailListenerRole.Receive)]
    [InlineData(MailListenerRole.Submission)]
    public async Task Random_bytes_and_random_commands_never_crash_the_host_never_get_mail_accepted_and_free_every_slot(MailListenerRole role)
    {
        await using var harness = await ListenerHarness.StartAsync(role);
        var tasks = new List<Task<long>>();

        for (var seed = 1; seed <= 120; seed++)
        {
            tasks.Add(RunSessionAsync(harness, seed * 7919 + (int)role));
            if (tasks.Count % 8 == 0)
            {
                await Task.WhenAll(tasks.TakeLast(8));
            }
        }

        var received = await Task.WhenAll(tasks);

        // Bounded output: a banner plus short replies, never a flood.
        Assert.All(received, bytes => Assert.True(bytes < 64 * 1024, $"the server sent {bytes} bytes to a fuzzing client"));
        await HardLimitTests.WaitForOpenAsync(harness, 0);
        await AssertStillServesAsync(harness);

        // Nothing the fuzzers sent was accepted as mail: submission needs a login nobody has, and port 25 knows only alice and bob.
        Assert.Empty(harness.Sink.Outbound);
        Assert.All(harness.Sink.Inbound, mail => Assert.Contains(mail.Mailbox.LocalPart, _localMailboxes));
        Assert.All(harness.Sink.Inbound, mail => Assert.Equal("bazaar.test", mail.Mailbox.Domain));
        Assert.Empty(harness.Authenticator.Remotes);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task A_valid_conversation_with_random_corruption_never_leaks_to_a_non_local_recipient(int seedBase)
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive);
        var script = "EHLO c.example\r\nMAIL FROM:<a@elsewhere.example>\r\nRCPT TO:<alice@bazaar.test>\r\nRCPT TO:<victim@other.example>\r\nDATA\r\nSubject: s\r\n\r\nbody\r\n.\r\nQUIT\r\n";

        for (var i = 0; i < 40; i++)
        {
            var random = new Random(seedBase * 1000 + i);
            var bytes = Encoding.ASCII.GetBytes(script);
            for (var flips = random.Next(0, 4); flips > 0; flips--)
            {
                bytes[random.Next(bytes.Length)] = (byte)random.Next(32, 127);
            }

            using var raw = await harness.ConnectRawAsync();
            await raw.ReadAsync();
            await raw.WriteAsync(bytes);
            await raw.IsClosedAsync(800);
        }

        await HardLimitTests.WaitForOpenAsync(harness, 0);
        Assert.All(harness.Sink.Inbound, mail => Assert.Equal(new MailboxRef("bazaar.test", "alice"), mail.Mailbox));
        await AssertStillServesAsync(harness);
    }

    [Fact]
    public async Task The_line_limit_holds_for_any_chunking_of_random_input()
    {
        for (var seed = 1; seed <= 200; seed++)
        {
            var random = new Random(seed);
            var longest = 0;
            var current = 0;
            var data = new byte[random.Next(1, 6000)];
            random.NextBytes(data);
            for (var i = 0; i < data.Length; i++)
            {
                if (random.Next(150) == 0)
                {
                    data[i] = (byte)'\n';
                }
                else if (data[i] == (byte)'\n')
                {
                    data[i] = (byte)'x';
                }
            }

            foreach (var b in data)
            {
                current = b == (byte)'\n' ? 0 : current + 1;
                longest = Math.Max(longest, current);
            }

            using var inner = new ChunkedStream(data, random);
            using var limited = new LimitedStream(inner, 998, TimeSpan.FromSeconds(5));
            var buffer = new byte[512];
            var threw = false;
            try
            {
                while (await limited.ReadAsync(buffer, TestContext.Current.CancellationToken) > 0)
                {
                }
            }
            catch (LineTooLongException)
            {
                threw = true;
            }

            // A line of 998 bytes and its CR fits; anything longer must stop the read, however the bytes were chunked.
            Assert.Equal(longest > 999, threw);
        }
    }

    /// <summary>Serves a byte array in random-sized pieces.</summary>
    private sealed class ChunkedStream(byte[] data, Random random) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, random.Next(1, 400))], cancellationToken);
    }
}
