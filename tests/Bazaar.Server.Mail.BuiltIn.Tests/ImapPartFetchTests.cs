using System.Globalization;
using Bazaar.Server.Mail.BuiltIn.Tests.Support;
using Bazaar.Server.Mail.MimeKit.Imap;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using MimeKit;

namespace Bazaar.Server.Mail.BuiltIn.Tests;

/// <summary>FETCH of numbered parts: BODY[n], BODY[n.MIME], BODY[n.HEADER], BODY[n.TEXT] and the partial forms (doc 22, WP9 IMAP as built).</summary>
public class ImapPartFetchTests
{
    // 1 multipart/alternative { 1.1 text/plain quoted-printable, 1.2 text/html }, 2 pdf base64, 3 rfc822 with a multipart body
    // { 3.1 text/plain, 3.2 multipart/mixed { 3.2.1, 3.2.2 } }, 4 rfc822 with a plain body (4.1).
    private const string _nested =
        "From: carol@example.test\r\nTo: alice@bazaar.test\r\nSubject: Parts\r\nMIME-Version: 1.0\r\n" +
        "Content-Type: multipart/mixed; boundary=\"o\"\r\n\r\n" +
        "preamble\r\n" +
        "--o\r\nContent-Type: multipart/alternative; boundary=\"a\"\r\n\r\n" +
        "--a\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\ncaf=C3=A9 =\r\nsoft\r\n" +
        "--a\r\nContent-Type: text/html; charset=utf-8\r\n\r\n<p>caf&eacute;</p>\r\n" +
        "--a--\r\n" +
        "--o\r\nContent-Type: application/pdf; name=report.pdf\r\nContent-Disposition: attachment; filename=report.pdf\r\n" +
        "Content-Transfer-Encoding: base64\r\n\r\nJVBERi0xLjQK\r\nAAAA\r\n" +
        "--o\r\nContent-Type: message/rfc822\r\n\r\n" +
        "From: dave@example.test\r\nSubject: Inner multi\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=\"i\"\r\n\r\n" +
        "--i\r\nContent-Type: text/plain\r\n\r\ninner one\r\n" +
        "--i\r\nContent-Type: multipart/mixed; boundary=\"j\"\r\n\r\n" +
        "--j\r\nContent-Type: text/plain\r\n\r\ndeep a\r\n" +
        "--j\r\nContent-Type: text/plain\r\n\r\ndeep b\r\n" +
        "--j--\r\n" +
        "--i--\r\n" +
        "--o\r\nContent-Type: message/rfc822\r\n\r\n" +
        "From: erin@example.test\r\nSubject: Inner plain\r\nContent-Type: text/plain\r\n\r\nplain inner\r\nline two\r\n" +
        "--o--\r\nepilogue\r\n";

    private static async Task<SessionHarness> OpenAsync(string message, IImapMessagePartReader? parts = null)
    {
        var h = new SessionHarness(structureReader: new MimeKitImapStructureReader(), partReader: parts ?? new MimeKitImapPartReader());
        h.Read.Add(h.AliceId, message);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");
        return h;
    }

    /// <summary>The literal that follows the first response line, or null for NIL.</summary>
    private static string? Literal(List<string> reply) => reply.FirstOrDefault(l => l.StartsWith("<literal>", StringComparison.Ordinal))?["<literal>".Length..];

    private static string Slice(string text, string from, string? to = null)
    {
        var start = text.IndexOf(from, StringComparison.Ordinal);
        var end = to is null ? text.Length : text.IndexOf(to, start, StringComparison.Ordinal);
        return text[start..end];
    }

    [Fact]
    public async Task A_text_part_and_an_attachment_come_back_as_stored_and_not_decoded()
    {
        await using var h = await OpenAsync(_nested);

        var text = await h.CommandAsync("a", "FETCH 1 BODY.PEEK[1.1]");
        var html = await h.CommandAsync("b", "FETCH 1 BODY.PEEK[1.2]");
        var pdf = await h.CommandAsync("c", "FETCH 1 BODY.PEEK[2]");

        // The quoted-printable stays encoded, and the literal size is the byte count of what follows.
        Assert.Equal("caf=C3=A9 =\r\nsoft", Literal(text));
        Assert.Contains("* 1 FETCH (BODY[1.1] {17}", text);
        Assert.Equal("<p>caf&eacute;</p>", Literal(html));
        Assert.Equal("JVBERi0xLjQK\r\nAAAA", Literal(pdf));
        Assert.Contains("* 1 FETCH (BODY[2] {18}", pdf);
        Assert.StartsWith("a OK", text[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task A_part_with_a_multipart_body_returns_its_delimiters_as_stored()
    {
        await using var h = await OpenAsync(_nested);

        var reply = await h.CommandAsync("a", "FETCH 1 BODY.PEEK[1]");

        var body = Literal(reply)!;
        Assert.StartsWith("--a\r\nContent-Type: text/plain", body, StringComparison.Ordinal);
        Assert.EndsWith("--a--", body, StringComparison.Ordinal);
        Assert.Contains($"BODY[1] {{{body.Length}}}", string.Join('\n', reply), StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Mime_returns_the_header_block_of_the_part_with_its_blank_line()
    {
        await using var h = await OpenAsync(_nested);

        var pdf = await h.CommandAsync("a", "FETCH 1 BODY.PEEK[2.MIME]");
        var alt = await h.CommandAsync("b", "FETCH 1 BODY.PEEK[1.1.MIME]");

        Assert.Equal(
            "Content-Type: application/pdf; name=report.pdf\r\nContent-Disposition: attachment; filename=report.pdf\r\nContent-Transfer-Encoding: base64\r\n\r\n",
            Literal(pdf));
        Assert.Equal("Content-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\n", Literal(alt));
        await h.FinishAsync();
    }

    [Fact]
    public async Task Nested_message_rfc822_parts_are_numbered_like_the_body_structure()
    {
        await using var h = await OpenAsync(_nested);

        var whole = await h.CommandAsync("a", "FETCH 1 BODY.PEEK[3]");
        var header = await h.CommandAsync("b", "FETCH 1 BODY.PEEK[3.HEADER]");
        var text = await h.CommandAsync("c", "FETCH 1 BODY.PEEK[3.TEXT]");
        var first = await h.CommandAsync("d", "FETCH 1 BODY.PEEK[3.1]");
        var deepB = await h.CommandAsync("e", "FETCH 1 BODY.PEEK[3.2.2]");
        var innerMulti = await h.CommandAsync("f", "FETCH 1 BODY.PEEK[3.2]");
        var plain = await h.CommandAsync("g", "FETCH 1 BODY.PEEK[4.1]");
        var plainMime = await h.CommandAsync("h", "FETCH 1 BODY.PEEK[4.1.MIME]");
        var partMime = await h.CommandAsync("i", "FETCH 1 BODY.PEEK[3.MIME]");

        Assert.Equal("Content-Type: message/rfc822\r\n\r\n", Literal(partMime));
        var inner = Literal(whole)!;
        Assert.StartsWith("From: dave@example.test\r\nSubject: Inner multi", inner, StringComparison.Ordinal);
        Assert.EndsWith("--i--", inner, StringComparison.Ordinal);
        Assert.Equal(Slice(inner, "From:", "--i\r\n"), Literal(header));
        Assert.EndsWith("\r\n\r\n", Literal(header), StringComparison.Ordinal);
        Assert.Equal(Slice(inner, "--i\r\n"), Literal(text));
        Assert.Equal("inner one", Literal(first));
        Assert.Equal("deep b", Literal(deepB));
        Assert.StartsWith("--j\r\nContent-Type: text/plain\r\n\r\ndeep a", Literal(innerMulti), StringComparison.Ordinal);
        Assert.Equal("plain inner\r\nline two", Literal(plain));
        // The body of a plain inner message is part 1 and its MIME block is the inner message header.
        Assert.StartsWith("From: erin@example.test", Literal(plainMime), StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Header_sections_of_a_part_filter_fields_and_keep_the_blank_line()
    {
        await using var h = await OpenAsync(_nested);

        var only = await h.CommandAsync("a", "FETCH 1 BODY.PEEK[3.HEADER.FIELDS (subject)]");
        var not = await h.CommandAsync("b", "FETCH 1 BODY.PEEK[3.HEADER.FIELDS.NOT (Subject Content-Type MIME-Version)]");
        var top = await h.CommandAsync("c", "FETCH 1 BODY.PEEK[HEADER.FIELDS.NOT (To MIME-Version Content-Type)]");
        var none = await h.CommandAsync("d", "FETCH 1 BODY.PEEK[3.HEADER.FIELDS (X-Nothing)]");

        Assert.Equal("Subject: Inner multi\r\n\r\n", Literal(only));
        Assert.Equal("From: dave@example.test\r\n\r\n", Literal(not));
        Assert.Equal("From: carol@example.test\r\nSubject: Parts\r\n\r\n", Literal(top));
        Assert.Equal("\r\n", Literal(none));
        Assert.Contains("BODY[3.HEADER.FIELDS (subject)]", string.Join('\n', only), StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Partial_ranges_apply_to_the_part_and_the_response_names_the_origin()
    {
        await using var h = await OpenAsync(_nested);

        var middle = await h.CommandAsync("a", "FETCH 1 BODY.PEEK[2]<4.4>");
        var tail = await h.CommandAsync("b", "FETCH 1 BODY.PEEK[2]<14.100>");
        var past = await h.CommandAsync("c", "FETCH 1 BODY.PEEK[2]<500.10>");
        var mime = await h.CommandAsync("d", "FETCH 1 BODY.PEEK[2.MIME]<0.12>");

        Assert.Contains("* 1 FETCH (BODY[2]<4> {4}", middle);
        Assert.Equal("Ri0x", Literal(middle));
        Assert.Contains("* 1 FETCH (BODY[2]<14> {4}", tail);
        Assert.Equal("AAAA", Literal(tail));
        Assert.Contains("* 1 FETCH (BODY[2]<500> {0}", past);
        Assert.Equal("Content-Type", Literal(mime));
        await h.FinishAsync();
    }

    [Fact]
    public async Task A_missing_or_invalid_section_answers_nil_and_keeps_the_session()
    {
        await using var h = await OpenAsync(_nested);

        var sections = new[] { "9", "0", "1.9", "2.1", "2.HEADER", "2.TEXT", "1.1.HEADER", "MIME", "3.9.9", "3.2.3", "4.2", "999999999.1", "4.1.1" };
        var tag = 0;
        foreach (var section in sections)
        {
            var reply = await h.CommandAsync("t" + ++tag, $"FETCH 1 BODY.PEEK[{section}]");
            Assert.Contains($"* 1 FETCH (BODY[{section}] NIL)", reply);
            Assert.StartsWith($"t{tag} OK", reply[^1], StringComparison.Ordinal);
        }

        var alive = await h.CommandAsync("z", "FETCH 1 (FLAGS BODY.PEEK[1.1])");
        Assert.Equal("caf=C3=A9 =\r\nsoft", Literal(alive));
        await h.FinishAsync();
    }

    [Theory]
    [InlineData("BODY[1..2]")]
    [InlineData("BODY[1.]")]
    [InlineData("BODY[.1]")]
    [InlineData("BODY[1.FOO]")]
    [InlineData("BODY[x]")]
    [InlineData("BODY[1.HEADER.FIELDS]")]
    [InlineData("BODY[1.HEADER.FIELDS ()]")]
    [InlineData("BODY[1.2.3.4.5.6.7.8.9.10.11.12.13.14.15.16.17]")]
    [InlineData("BODY[99999999999]")]
    public async Task A_malformed_section_is_a_syntax_error_and_the_session_continues(string item)
    {
        await using var h = await OpenAsync(_nested);

        var reply = await h.CommandAsync("a", "FETCH 1 " + item);
        var next = await h.CommandAsync("b", "NOOP");

        Assert.StartsWith("a BAD", reply[^1], StringComparison.Ordinal);
        Assert.StartsWith("b OK", next[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task A_body_part_without_peek_sets_seen_and_peek_does_not()
    {
        await using var h = new SessionHarness(structureReader: new MimeKitImapStructureReader(), partReader: new MimeKitImapPartReader());
        var uid = h.Read.Add(h.AliceId, _nested);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var peek = await h.CommandAsync("a", "FETCH 1 BODY.PEEK[1.1]");
        Assert.Equal(MailMarks.None, h.Read.FlagsOf(h.AliceId, uid));
        var read = await h.CommandAsync("b", "FETCH 1 BODY[1.1]");

        Assert.DoesNotContain(peek, l => l.Contains("\\Seen", StringComparison.Ordinal));
        Assert.Contains(read, l => l.StartsWith("* 1 FETCH (FLAGS (\\Seen) BODY[1.1] {17}", StringComparison.Ordinal));
        Assert.Equal(MailMarks.Seen, h.Read.FlagsOf(h.AliceId, uid));
        await h.FinishAsync();
    }

    [Fact]
    public async Task Part_content_that_looks_like_protocol_is_only_ever_literal_bytes()
    {
        const string message =
            "From: x@example.test\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=\"b\"\r\n\r\n" +
            "--b\r\nContent-Type: text/plain\r\n\r\n* 1 EXPUNGE\r\na OK done\r\n{3}\r\nBYE\r\n" +
            "--b--\r\n";
        await using var h = await OpenAsync(message);

        var reply = await h.CommandAsync("a", "FETCH 1 BODY.PEEK[1]");
        var next = await h.CommandAsync("b", "NOOP");

        Assert.Equal("* 1 EXPUNGE\r\na OK done\r\n{3}\r\nBYE", Literal(reply));
        Assert.Contains("* 1 FETCH (BODY[1] {32}", reply);
        Assert.StartsWith("b OK", next[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Without_the_part_reader_numbered_sections_are_refused_with_no_cannot()
    {
        await using var h = new SessionHarness(structureReader: new MimeKitImapStructureReader());
        h.Read.Add(h.AliceId, _nested);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var part = await h.CommandAsync("a", "FETCH 1 BODY.PEEK[1.1]");
        var whole = await h.CommandAsync("b", "FETCH 1 BODY.PEEK[HEADER]");

        Assert.StartsWith("a NO [CANNOT]", part[^1], StringComparison.Ordinal);
        Assert.StartsWith("b OK", whole[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task A_part_reader_that_throws_or_returns_nothing_gives_nil()
    {
        foreach (IImapMessagePartReader reader in new IImapMessagePartReader[] { new ThrowingPartReader(), new NullPartReader(), new WildPartReader() })
        {
            await using var h = await OpenAsync(_nested, reader);

            var part = await h.CommandAsync("a", "FETCH 1 (BODY.PEEK[1.1] BODY.PEEK[2.MIME])");
            var next = await h.CommandAsync("b", "NOOP");

            Assert.Contains("* 1 FETCH (BODY[1.1] NIL BODY[2.MIME] NIL)", part);
            Assert.StartsWith("a OK", part[^1], StringComparison.Ordinal);
            Assert.StartsWith("b OK", next[^1], StringComparison.Ordinal);
            await h.FinishAsync();
        }
    }

    [Fact]
    public async Task A_message_over_the_fetch_body_cap_is_refused_for_parts_as_for_whole_bodies()
    {
        var options = ImapListenerOptions.Create(System.Net.IPAddress.Loopback, 0, maxFetchMessages: 2);
        await using var h = new SessionHarness(options, structureReader: new MimeKitImapStructureReader(), partReader: new MimeKitImapPartReader());
        for (var i = 0; i < 3; i++)
        {
            h.Read.Add(h.AliceId, _nested);
        }

        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var reply = await h.CommandAsync("a", "FETCH 1:3 BODY.PEEK[1.1]");

        Assert.StartsWith("a NO [LIMIT]", reply[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Mailkit_fetches_a_text_part_and_an_attachment_part_by_number()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = new ImapListenerHarness(structureReader: new MimeKitImapStructureReader(), partReader: new MimeKitImapPartReader());
        h.Read.Add(h.AliceId, _nested);
        var secret = await h.SecretAsync("alice");

        using var client = await ConnectAsync(h, secret);
        var inbox = client.Inbox;
        await inbox.OpenAsync(FolderAccess.ReadOnly, ct);
        var summary = Assert.Single(await inbox.FetchAsync(0, -1, MessageSummaryItems.UniqueId | MessageSummaryItems.BodyStructure, ct));

        var text = Assert.IsType<TextPart>(await inbox.GetBodyPartAsync(summary.UniqueId, summary.TextBody!, ct));
        Assert.Equal("café soft", text.Text);

        var attachment = Assert.IsAssignableFrom<MimePart>(await inbox.GetBodyPartAsync(summary.UniqueId, summary.Attachments.First(a => a.FileName == "report.pdf"), ct));
        using var content = new MemoryStream();
        await attachment.Content!.DecodeToAsync(content, ct);
        Assert.Equal(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x34, 0x0A, 0, 0, 0 }, content.ToArray());

        await client.DisconnectAsync(true, ct);
    }

    [Fact]
    public async Task Mailkit_fetches_a_part_of_a_nested_rfc822_message_and_a_partial_range()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = new ImapListenerHarness(structureReader: new MimeKitImapStructureReader(), partReader: new MimeKitImapPartReader());
        h.Read.Add(h.AliceId, _nested);
        var secret = await h.SecretAsync("alice");

        using var client = await ConnectAsync(h, secret);
        var inbox = client.Inbox;
        await inbox.OpenAsync(FolderAccess.ReadOnly, ct);
        var summary = Assert.Single(await inbox.FetchAsync(0, -1, MessageSummaryItems.UniqueId | MessageSummaryItems.BodyStructure, ct));

        // MailKit numbers the parts itself from the BODYSTRUCTURE we sent, so this checks our numbering against an independent one.
        var message3 = summary.BodyParts.OfType<BodyPartMessage>().Single(p => p.PartSpecifier == "3");
        var inner3 = Assert.IsType<BodyPartMultipart>(message3.Body);
        var deep = Assert.IsType<BodyPartText>(Assert.IsType<BodyPartMultipart>(inner3.BodyParts[1]).BodyParts[1]);
        Assert.Equal("3.2.2", deep.PartSpecifier);
        var part = Assert.IsType<TextPart>(await inbox.GetBodyPartAsync(summary.UniqueId, deep, ct));
        Assert.Equal("deep b", part.Text);

        // The single-part body of an encapsulated message is part 4.1 by RFC 3501 (MailKit labels it "4"), so it is fetched by number.
        using var plain = await inbox.GetStreamAsync(summary.UniqueId, "4.1", ct);
        using var plainReader = new StreamReader(plain);
        Assert.Equal("plain inner\r\nline two", await plainReader.ReadToEndAsync(ct));

        using var stream = await inbox.GetStreamAsync(summary.UniqueId, "2", 4, 4, ct);
        using var reader = new StreamReader(stream);
        Assert.Equal("Ri0x", await reader.ReadToEndAsync(ct));

        var headers = await inbox.GetHeadersAsync(summary.UniqueId, summary.BodyParts.OfType<BodyPartMessage>().Single(p => p.PartSpecifier == "3"), ct);
        Assert.Equal("message/rfc822", headers[HeaderId.ContentType]);

        using var innerHeader = await inbox.GetStreamAsync(summary.UniqueId, "3.HEADER", ct);
        using var innerHeaderReader = new StreamReader(innerHeader);
        Assert.Contains("Subject: Inner multi\r\n", await innerHeaderReader.ReadToEndAsync(ct), StringComparison.Ordinal);
        await client.DisconnectAsync(true, ct);
    }

    private static async Task<ImapClient> ConnectAsync(ImapListenerHarness h, string secret)
    {
        var client = new ImapClient();
#pragma warning disable CA5359 // Loopback test with a throwaway self-signed certificate.
        client.ServerCertificateValidationCallback = (_, _, _, _) => true;
#pragma warning restore CA5359
        await client.ConnectAsync("localhost", h.Port, SecureSocketOptions.SslOnConnect, TestContext.Current.CancellationToken);
        await client.AuthenticateAsync($"alice@{SessionHarness.Domain}", secret, TestContext.Current.CancellationToken);
        return client;
    }

    private sealed class ThrowingPartReader : IImapMessagePartReader
    {
        public ImapPartMap? Read(ReadOnlyMemory<byte> raw) => throw new InvalidOperationException("boom");
    }

    private sealed class NullPartReader : IImapMessagePartReader
    {
        public ImapPartMap? Read(ReadOnlyMemory<byte> raw) => null;
    }

    /// <summary>A reader that lies: ranges outside the message and negative lengths must never become a read past the buffer.</summary>
    private sealed class WildPartReader : IImapMessagePartReader
    {
        public ImapPartMap? Read(ReadOnlyMemory<byte> raw) => new(new Dictionary<string, ImapPartRanges>
        {
            ["1.1"] = new(new ImapByteRange(-5, 10), new ImapByteRange(raw.Length - 1, 100), null, null),
            ["2"] = new(new ImapByteRange(int.MaxValue, int.MaxValue), new ImapByteRange(0, -1), null, null),
        });
    }
}
