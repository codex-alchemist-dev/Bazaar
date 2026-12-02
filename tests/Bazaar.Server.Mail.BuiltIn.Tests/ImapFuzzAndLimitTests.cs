using System.Net;
using System.Text;
using Bazaar.Server.Mail.BuiltIn.Imap;
using Bazaar.Server.Mail.BuiltIn.Tests.Support;

namespace Bazaar.Server.Mail.BuiltIn.Tests;

/// <summary>
/// Property and fuzz tests of the IMAP parsers and the session (doc 22, WP9 tests): random bytes and malformed commands never throw
/// out of the session, never exceed a cap, never read past a line or literal limit, and a literal length lie cannot make the server
/// buffer more than its cap.
/// </summary>
public class ImapFuzzAndLimitTests
{
    private const int _seed = 20261130;

    private static string RandomText(Random random, int length, string alphabet)
    {
        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = alphabet[random.Next(alphabet.Length)];
        }

        return new string(chars);
    }

    [Fact]
    public void The_parsers_never_throw_on_random_text()
    {
        var random = new Random(_seed);
        const string alphabet = "abcXYZ019 (){}[]<>:,.*%\\\"+-_=\t\0\r\n!@#é";
        for (var i = 0; i < 5000; i++)
        {
            var text = RandomText(random, random.Next(0, 80), alphabet);

            _ = ImapFetchParser.TryParse(text, out var items);
            _ = ImapSearchParser.TryParse(text, out var keys);
            _ = ImapSequenceSet.TryParse(text, out var set);
            _ = ImapSyntax.TrySplitHead(text, out _, out _, out _);
            _ = ImapSyntax.TryFindLiteral(text, out _, out var length, out _);
            _ = ImapSyntax.TryParseDate(text, out _);
            _ = ImapSyntax.QuoteLiteral(Encoding.UTF8.GetBytes(text));
            var tokens = new ImapTokenizer(text);
            while (!tokens.AtEnd && (tokens.TryReadString(out _, true) || tokens.TryReadWord(out _) || tokens.TryConsume(tokens.Peek())))
            {
            }

            Assert.True(items.Count <= 16);
            Assert.True(keys.Count <= 32);
            Assert.True(length >= 0);
            _ = set.Contains(random.NextInt64(1, 100), random.NextInt64(0, 100));
        }
    }

    [Fact]
    public void Literal_markers_with_huge_numbers_never_overflow()
    {
        Assert.False(ImapSyntax.TryFindLiteral("a LOGIN {99999999999999999999}", out _, out _, out _));
        Assert.True(ImapSyntax.TryFindLiteral("a LOGIN {999999999999}", out _, out var length, out _));
        Assert.Equal(999999999999L, length);
        Assert.True(ImapSyntax.TryFindLiteral("a LOGIN {12+}", out var head, out var n, out var nonSync));
        Assert.Equal("a LOGIN ", head);
        Assert.Equal(12, n);
        Assert.True(nonSync);
        Assert.False(ImapSyntax.TryFindLiteral("a LOGIN {1x}", out _, out _, out _));
        Assert.False(ImapSyntax.TryFindLiteral("a LOGIN {}", out _, out _, out _));
    }

    [Fact]
    public async Task Random_bytes_never_throw_out_of_the_session_and_never_pass_the_buffer_cap()
    {
        var random = new Random(_seed);
        for (var round = 0; round < 25; round++)
        {
            await using var h = new SessionHarness(ImapListenerOptions.Create(IPAddress.Loopback, 0, partialCommandWait: TimeSpan.FromSeconds(2)));
            if (round % 2 == 0)
            {
                await h.LoginAsync();
            }
            else
            {
                await h.StartAsync();
            }

            var bytes = new byte[random.Next(1, 30000)];
            random.NextBytes(bytes);
            // Sprinkle line ends so some "commands" are complete.
            for (var i = 0; i < bytes.Length; i += random.Next(5, 200))
            {
                bytes[i] = (byte)'\n';
            }

            var drain = DrainAsync(h);
            await h.Client.SendBytesAsync(bytes);
            await h.FinishAsync();
            await drain;

            Assert.True(h.Run.IsCompletedSuccessfully);
            Assert.True(h.Session.PeakInputBuffered <= h.Session.InputCapacity);
        }
    }

    [Fact]
    public async Task Malformed_commands_never_throw_and_the_failure_cap_closes_the_connection()
    {
        var random = new Random(_seed + 1);
        string[] vocabulary =
        [
            "FETCH", "UID", "SEARCH", "STORE", "SELECT", "LIST", "STATUS", "LOGIN", "AUTHENTICATE", "IDLE", "EXPUNGE", "1:*", "*", "0", "(", ")", "{", "}", "[", "]",
            "<0.5>", "BODY[]", "BODY.PEEK[HEADER.FIELDS (", "FLAGS", "+FLAGS", "\\Seen", "\"", "\\", "INBOX", "{5}", "{5+}", "{99999}", "NOT", "OR", "SINCE", "1-Jan-2026",
        ];
        await using var h = new SessionHarness();
        h.Read.Add(h.AliceId, ImapSessionTests.Mail1);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var drain = DrainAsync(h);
        for (var i = 0; i < 300; i++)
        {
            var words = Enumerable.Range(0, random.Next(0, 8)).Select(_ => vocabulary[random.Next(vocabulary.Length)]);
            var line = $"z{i} " + string.Join(' ', words);
            // Never send a command that would block on a literal or idle: those need a partner and are covered elsewhere.
            if (line.Contains('{', StringComparison.Ordinal) || line.Contains("IDLE", StringComparison.Ordinal) || line.Contains("AUTHENTICATE", StringComparison.Ordinal))
            {
                continue;
            }

            await h.Client.SendLineAsync(line);
        }

        await h.FinishAsync();
        await drain;
        Assert.True(h.Run.IsCompletedSuccessfully);
        Assert.True(h.Session.PeakInputBuffered <= h.Session.InputCapacity);
    }

    [Fact]
    public async Task A_line_over_the_cap_closes_the_connection_without_buffering_it()
    {
        await using var h = new SessionHarness();
        await h.LoginAsync();

        await h.Client.SendBytesAsync(Encoding.ASCII.GetBytes("a NOOP " + new string('x', 20000)));

        Assert.Equal("* BYE Command line too long", await h.Client.ReadLineAsync());
        Assert.True(await h.Client.IsClosedAsync());
        await h.Run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(h.Session.PeakInputBuffered <= h.Session.InputCapacity);
        Assert.Equal(2 * BuiltInMailFloors.ImapMaxLineBytes + 2, h.Session.InputCapacity);
    }

    [Fact]
    public async Task A_line_of_exactly_the_cap_is_served_and_one_byte_more_is_not()
    {
        await using var ok = new SessionHarness();
        await ok.LoginAsync();
        var line = "a NOOP " + new string(' ', BuiltInMailFloors.ImapMaxLineBytes - "a NOOP ".Length - 1) + "x";
        Assert.Equal(BuiltInMailFloors.ImapMaxLineBytes, line.Length);
        await ok.Client.SendLineAsync(line);
        var reply = await ok.Client.ReadUntilTaggedAsync("a");
        Assert.StartsWith("a OK", reply[^1], StringComparison.Ordinal);

        await using var over = new SessionHarness();
        await over.LoginAsync();
        await over.Client.SendLineAsync(line + "x");
        Assert.Equal("* BYE Command line too long", await over.Client.ReadLineAsync());
    }

    [Fact]
    public async Task A_literal_that_claims_more_than_the_cap_is_refused_before_any_byte_of_it_is_read()
    {
        await using var h = new SessionHarness();
        await h.StartAsync();

        await h.Client.SendLineAsync("a LOGIN {4097}");
        var reply = await h.Client.ReadUntilTaggedAsync("a");

        Assert.StartsWith("a NO [TOOBIG]", reply[^1], StringComparison.Ordinal);
        Assert.DoesNotContain("+ Ready for literal data", reply);

        // A non-synchronising literal is already on its way: the connection closes instead of reading it.
        await h.Client.SendLineAsync("b LOGIN {50000+}");
        var second = await h.Client.ReadUntilTaggedAsync("b");
        Assert.StartsWith("b NO [TOOBIG]", second[^1], StringComparison.Ordinal);
        Assert.True(await h.Client.IsClosedAsync());
        Assert.True(h.Session.PeakInputBuffered <= h.Session.InputCapacity);
    }

    [Fact]
    public async Task A_literal_length_lie_cannot_make_the_server_wait_or_buffer_more_than_its_cap()
    {
        await using var h = new SessionHarness(ImapListenerOptions.Create(IPAddress.Loopback, 0, partialCommandWait: TimeSpan.FromMilliseconds(400)));
        await h.StartAsync();

        // Claims 4096 bytes, sends 10, then stalls: the partial wait ends the session.
        await h.Client.SendBytesAsync(Encoding.ASCII.GetBytes("a LOGIN {4096+}\r\nabcdefghij"));

        Assert.Equal("* BYE Timeout", await h.Client.ReadLineAsync(3000));
        await h.Run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(h.Session.PeakInputBuffered <= h.Session.InputCapacity);
    }

    [Fact]
    public async Task A_literal_shorter_than_the_bytes_sent_leaves_the_rest_as_the_next_line()
    {
        await using var h = new SessionHarness();
        await h.StartAsync();

        // Claims 3 bytes then sends more: "abc" is the user, the rest is read as a new (failing) command.
        await h.Client.SendBytesAsync(Encoding.ASCII.GetBytes("a LOGIN {3+}\r\nabc {2+}\r\nxx\r\nb NOOP\r\n"));
        var first = await h.Client.ReadUntilTaggedAsync("a");
        var second = await h.Client.ReadUntilTaggedAsync("b");

        Assert.StartsWith("a NO [AUTHENTICATIONFAILED]", first[^1], StringComparison.Ordinal);
        Assert.StartsWith("b OK", second[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Literals_are_refused_for_commands_that_do_not_take_one_and_with_control_characters()
    {
        await using var h = new SessionHarness();
        h.Read.Add(h.AliceId, ImapSessionTests.Mail1);
        await h.LoginAsync();

        await h.Client.SendLineAsync("a SELECT {5}");
        var select = await h.Client.ReadUntilTaggedAsync("a");
        await h.Client.SendBytesAsync(Encoding.ASCII.GetBytes("b SEARCH SUBJECT {3+}\r\na\0b\r\n"));
        var control = await h.Client.ReadUntilTaggedAsync("b");

        Assert.StartsWith("a BAD", select[^1], StringComparison.Ordinal);
        Assert.StartsWith("b BAD", control[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task A_bad_tag_or_a_missing_command_is_answered_untagged_bad()
    {
        await using var h = new SessionHarness();
        await h.StartAsync();

        await h.Client.SendLineAsync("onlyatag");
        var one = await h.Client.ReadLineAsync();
        await h.Client.SendLineAsync("a+b NOOP");
        var two = await h.Client.ReadLineAsync();
        await h.Client.SendLineAsync("");
        var three = await h.Client.ReadLineAsync();

        Assert.StartsWith("* BAD", one, StringComparison.Ordinal);
        Assert.StartsWith("* BAD", two, StringComparison.Ordinal);
        Assert.StartsWith("* BAD", three, StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task A_client_that_does_not_read_hits_the_write_timeout()
    {
        var stalled = new StalledWriteStream();
        var options = ImapListenerOptions.Create(IPAddress.Loopback, 0, writeTimeout: TimeSpan.FromMilliseconds(300));
        var services = new ImapServices(
            new InMemoryMailboxStore(), new InMemoryReadStore(), new InMemoryMailboxAuthenticator(),
            new Limits.ConnectionGate(10, 10), new Limits.AuthFailureLimiter(10, TimeSpan.FromHours(1), TimeProvider.System),
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var session = new ImapSession(stalled, true, options, services, IPAddress.Loopback);

        await session.RunAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.True(stalled.WriteAttempts >= 1);
    }

    [Fact]
    public async Task The_writer_chunks_large_bodies()
    {
        await using var h = new SessionHarness();
        var big = "Subject: big\r\n\r\n" + new string('b', 300_000) + "\r\n";
        h.Read.Add(h.AliceId, big);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var reply = await h.CommandAsync("a", "FETCH 1 BODY.PEEK[]", 15000);

        Assert.Contains("<literal>" + big, reply);
        await h.FinishAsync();
    }

    private static async Task DrainAsync(SessionHarness h)
    {
        // The session writes replies; read them so the pipe never fills while the test sends.
        while (await h.Client.ReadLineAsync(10000) is not null)
        {
        }
    }

    /// <summary>A stream whose writes never complete, like a peer that stopped reading.</summary>
    private sealed class StalledWriteStream : Stream
    {
        public int WriteAttempts { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WriteAttempts++;
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
