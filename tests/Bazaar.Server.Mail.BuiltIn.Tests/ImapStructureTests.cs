using System.Net;
using System.Text;
using Bazaar.Server.Mail.BuiltIn.Imap;
using Bazaar.Server.Mail.BuiltIn.Tests.Support;
using Bazaar.Server.Mail.MimeKit.Imap;
using MimeKit.Utils;

namespace Bazaar.Server.Mail.BuiltIn.Tests;

/// <summary>FETCH ENVELOPE, BODYSTRUCTURE, BODY and the ALL / FAST / FULL macros (doc 22, WP9 IMAP as built).</summary>
public class ImapStructureTests
{
    private const string _alternative =
        "From: =?utf-8?B?Wm/DqyBNw7xsbGVy?= <zoe@example.test>\r\n" +
        "To: Alice <alice@bazaar.test>, bob@bazaar.test\r\n" +
        "Cc: Team: carl@example.test, dora@example.test;\r\n" +
        "Subject: =?utf-8?B?SGVsbG8gV8O2cmxk?=\r\n" +
        "Date: Mon, 30 Nov 2026 12:00:00 +0000\r\n" +
        "Message-ID: <alt-1@example.test>\r\n" +
        "In-Reply-To: <prev@example.test>\r\n" +
        "MIME-Version: 1.0\r\n" +
        "Content-Type: multipart/alternative; boundary=\"b1\"\r\n" +
        "\r\n" +
        "--b1\r\n" +
        "Content-Type: text/plain; charset=utf-8\r\n" +
        "Content-Transfer-Encoding: 7bit\r\n" +
        "\r\n" +
        "plain one\r\nplain two\r\n" +
        "--b1\r\n" +
        "Content-Type: text/html; charset=utf-8\r\n" +
        "\r\n" +
        "<p>html</p>\r\n" +
        "--b1--\r\n";

    private const string _withAttachment =
        "From: carol@example.test\r\nTo: alice@bazaar.test\r\nSubject: Report\r\nMIME-Version: 1.0\r\n" +
        "Content-Type: multipart/mixed; boundary=\"m1\"\r\n\r\n" +
        "--m1\r\nContent-Type: text/plain\r\n\r\nSee attached.\r\n" +
        "--m1\r\nContent-Type: application/pdf; name=\"résumé.pdf\"\r\nContent-Disposition: attachment; filename=\"report.pdf\"\r\n" +
        "Content-Transfer-Encoding: base64\r\nContent-ID: <att1@example.test>\r\nContent-Description: The report\r\n\r\n" +
        "JVBERi0xLjQK\r\n" +
        "--m1--\r\n";

    private const string _nested =
        "From: carol@example.test\r\nTo: alice@bazaar.test\r\nSubject: Fwd\r\nMIME-Version: 1.0\r\n" +
        "Content-Type: multipart/mixed; boundary=\"o1\"\r\n\r\n" +
        "--o1\r\nContent-Type: text/plain\r\n\r\nForwarded below.\r\n" +
        "--o1\r\nContent-Type: message/rfc822\r\n\r\n" +
        "From: dave@example.test\r\nTo: carol@example.test\r\nSubject: Inner\r\nContent-Type: text/plain\r\n\r\ninner body\r\nline two\r\n" +
        "--o1--\r\n";

    private static MimeKitImapStructureReader Reader => new();

    [Fact]
    public async Task Envelope_and_body_of_a_simple_message_use_the_rfc_3501_syntax()
    {
        await using var h = new SessionHarness(structureReader: Reader);
        h.Read.Add(h.AliceId, ImapSessionTests.Mail1);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var reply = await h.CommandAsync("a", "FETCH 1 (ENVELOPE BODY)");

        const string address = "((\"Carol\" NIL \"carol\" \"example.test\"))";
        Assert.Equal(
            $"* 1 FETCH (ENVELOPE (NIL \"Hello world\" {address} {address} {address} ((NIL NIL \"alice\" \"bazaar.test\")) NIL NIL NIL \"<1@x>\") " +
            "BODY (\"TEXT\" \"PLAIN\" (\"CHARSET\" \"US-ASCII\") NIL NIL \"7BIT\" 10 1))",
            reply[0]);
        Assert.StartsWith("a OK", reply[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Multipart_alternative_lists_both_parts_and_the_non_ascii_names_leave_as_encoded_words()
    {
        await using var h = new SessionHarness(structureReader: Reader);
        h.Read.Add(h.AliceId, _alternative);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var envelope = (await h.CommandAsync("a", "FETCH 1 ENVELOPE"))[0];
        var body = (await h.CommandAsync("b", "FETCH 1 BODY"))[0];
        var structure = (await h.CommandAsync("c", "FETCH 1 BODYSTRUCTURE"))[0];

        Assert.True(IsAscii(envelope));
        Assert.Contains("\"Mon, 30 Nov 2026 12:00:00 +0000\"", envelope, StringComparison.Ordinal);
        Assert.Contains("\"<alt-1@example.test>\"", envelope, StringComparison.Ordinal);
        Assert.Contains("\"<prev@example.test>\"", envelope, StringComparison.Ordinal);
        Assert.Contains("(NIL NIL \"bob\" \"bazaar.test\")", envelope, StringComparison.Ordinal);
        // A group: start (NIL NIL name NIL), its members, then the end (NIL NIL NIL NIL).
        Assert.Contains("(NIL NIL \"Team\" NIL)(NIL NIL \"carl\" \"example.test\")(NIL NIL \"dora\" \"example.test\")(NIL NIL NIL NIL)", envelope, StringComparison.Ordinal);
        // The subject and the sender name were decoded and went out again as encoded words; a client decodes them to the real text.
        var subject = Between(envelope, "ENVELOPE (\"Mon, 30 Nov 2026 12:00:00 +0000\" \"", "\" ((");
        Assert.Equal("Hello Wörld", Rfc2047.DecodeText(Encoding.ASCII.GetBytes(subject)));
        Assert.Contains("\"=?utf-8?B?", envelope, StringComparison.Ordinal);

        Assert.Equal(
            "* 1 FETCH (BODY ((\"TEXT\" \"PLAIN\" (\"CHARSET\" \"utf-8\") NIL NIL \"7BIT\" 20 2)(\"TEXT\" \"HTML\" (\"CHARSET\" \"utf-8\") NIL NIL \"7BIT\" 11 1) \"ALTERNATIVE\"))",
            body);
        Assert.StartsWith("* 1 FETCH (BODYSTRUCTURE ((", structure, StringComparison.Ordinal);
        Assert.Contains(" \"ALTERNATIVE\" (\"BOUNDARY\" \"b1\") NIL NIL NIL)", structure, StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task An_attachment_shows_its_parameters_id_description_encoding_size_and_disposition()
    {
        await using var h = new SessionHarness(structureReader: Reader);
        h.Read.Add(h.AliceId, _withAttachment);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var reply = (await h.CommandAsync("a", "FETCH 1 BODYSTRUCTURE"))[0];
        var plain = (await h.CommandAsync("b", "FETCH 1 BODY"))[0];

        var name = Between(reply, "(\"APPLICATION\" \"PDF\" (\"NAME\" \"", "\")");
        Assert.Equal("résumé.pdf", Rfc2047.DecodeText(Encoding.ASCII.GetBytes(name)));
        Assert.Contains(" \"<att1@example.test>\" \"The report\" \"BASE64\" 12 NIL (\"ATTACHMENT\" (\"FILENAME\" \"report.pdf\")) NIL NIL)", reply, StringComparison.Ordinal);
        Assert.Contains("(\"TEXT\" \"PLAIN\" NIL NIL NIL \"7BIT\" 13 1 NIL NIL NIL NIL)", reply, StringComparison.Ordinal);
        Assert.Contains(" \"MIXED\" (\"BOUNDARY\" \"m1\") NIL NIL NIL)", reply, StringComparison.Ordinal);
        // The non-extensible BODY form has no extension data: no disposition, language or location, and no size line for an attachment.
        Assert.DoesNotContain("ATTACHMENT", plain, StringComparison.Ordinal);
        Assert.Contains("\"BASE64\" 12)", plain, StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task A_nested_rfc822_part_carries_its_own_envelope_body_and_line_count()
    {
        await using var h = new SessionHarness(structureReader: Reader);
        h.Read.Add(h.AliceId, _nested);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var reply = (await h.CommandAsync("a", "FETCH 1 BODY"))[0];

        Assert.Contains("(\"MESSAGE\" \"RFC822\" NIL NIL NIL \"7BIT\" ", reply, StringComparison.Ordinal);
        Assert.Contains("(NIL \"Inner\" ((NIL NIL \"dave\" \"example.test\")) ((NIL NIL \"dave\" \"example.test\")) ((NIL NIL \"dave\" \"example.test\")) ((NIL NIL \"carol\" \"example.test\")) NIL NIL NIL NIL) " +
            "(\"TEXT\" \"PLAIN\" NIL NIL NIL \"7BIT\" 20 2)", reply, StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task The_macros_all_fast_and_full_answer_the_items_the_rfc_names()
    {
        await using var h = new SessionHarness(structureReader: Reader);
        h.Read.Add(h.AliceId, ImapSessionTests.Mail1);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var all = (await h.CommandAsync("a", "FETCH 1 ALL"))[0];
        var fast = (await h.CommandAsync("b", "FETCH 1 FAST"))[0];
        var full = (await h.CommandAsync("c", "FETCH 1 FULL"))[0];
        var byUid = (await h.CommandAsync("d", "UID FETCH 1 ALL"))[0];

        Assert.StartsWith("* 1 FETCH (FLAGS () INTERNALDATE \"30-Nov-2026 12:00:00 +0000\" RFC822.SIZE ", all, StringComparison.Ordinal);
        Assert.Contains(" ENVELOPE (NIL \"Hello world\" ", all, StringComparison.Ordinal);
        Assert.DoesNotContain("BODY", all, StringComparison.Ordinal);
        Assert.Equal("* 1 FETCH (FLAGS () INTERNALDATE \"30-Nov-2026 12:00:00 +0000\" RFC822.SIZE " + ImapSessionTests.Mail1.Length + ")", fast);
        Assert.StartsWith("* 1 FETCH (FLAGS () INTERNALDATE", full, StringComparison.Ordinal);
        Assert.Contains(" ENVELOPE (", full, StringComparison.Ordinal);
        Assert.EndsWith(" BODY (\"TEXT\" \"PLAIN\" (\"CHARSET\" \"US-ASCII\") NIL NIL \"7BIT\" 10 1))", full, StringComparison.Ordinal);
        Assert.Contains("UID 1", byUid, StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Header_values_cannot_break_the_protocol_framing()
    {
        // Quotes, backslashes, a literal marker, bare CR and LF, folded lines, a tagged-line lookalike and a NUL in every field.
        var evil =
            "From: \"Evil\\\" \\\\ {5}\" <a\"b@exa\\mple.test>\r\n" +
            "To: x@example.test\r\n" +
            "Subject: hi\" \r\n A1 OK hacked\r\n * BYE {2000}\r\n" +
            "Date: Mon\r 30\u0000 Nov\r\n" +
            "Message-ID: <a\"b\\c@x>\r\n" +
            "Content-Type: text/plain; charset=\"utf\\\"-8\"\r\n" +
            "Content-Description: \"quoted\\\" {9}\r\n" +
            "\r\nbody\r\n";
        await using var h = new SessionHarness(structureReader: Reader);
        h.Read.Add(h.AliceId, evil);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var reply = await h.CommandAsync("a", "FETCH 1 (ENVELOPE BODYSTRUCTURE)");

        // One FETCH line and the tagged completion; nothing the message said became a line of its own.
        Assert.Equal(2, reply.Count);
        Assert.StartsWith("* 1 FETCH (ENVELOPE (", reply[0], StringComparison.Ordinal);
        Assert.StartsWith("a OK", reply[1], StringComparison.Ordinal);
        Assert.True(IsAscii(reply[0]));
        Assert.DoesNotContain('\0', reply[0]);
        AssertWellFormed(reply[0]);
        // The session is still in sync: the next command answers normally.
        var noop = await h.CommandAsync("n", "NOOP");
        Assert.StartsWith("n OK", noop[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Theory]
    [InlineData("")]
    [InlineData("\r\n\r\n")]
    [InlineData("no headers at all, just text\r\nsecond line")]
    [InlineData("Content-Type: multipart/mixed\r\n\r\nno boundary at all")]
    [InlineData("Content-Type: multipart/mixed; boundary=\"x\"\r\n\r\n--x\r\nContent-Type: \r\n\r\nbroken")]
    [InlineData("From: <<<>>>, ,;;;\r\nTo: \"unterminated\r\nSubject: =?utf-8?B?!!!bad!!!?=\r\n\r\nbody")]
    [InlineData("Content-Type: message/rfc822\r\n\r\n")]
    public async Task A_malformed_message_gets_a_structure_and_never_ends_the_session(string raw)
    {
        await using var h = new SessionHarness(structureReader: Reader);
        h.Read.Add(h.AliceId, raw);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var reply = await h.CommandAsync("a", "FETCH 1 (ENVELOPE BODYSTRUCTURE)");
        var after = await h.CommandAsync("b", "NOOP");

        Assert.Equal(2, reply.Count);
        Assert.StartsWith("* 1 FETCH (ENVELOPE (", reply[0], StringComparison.Ordinal);
        Assert.Contains("BODYSTRUCTURE (", reply[0], StringComparison.Ordinal);
        Assert.StartsWith("a OK", reply[1], StringComparison.Ordinal);
        AssertWellFormed(reply[0]);
        Assert.StartsWith("b OK", after[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task A_message_over_the_parse_limits_gets_the_minimal_structure()
    {
        var deep = new StringBuilder();
        for (var i = 0; i < 30; i++)
        {
            deep.Append("Content-Type: multipart/mixed; boundary=\"d").Append(i).Append("\"\r\n\r\n--d").Append(i).Append("\r\n");
        }

        deep.Append("Content-Type: text/plain\r\n\r\nx\r\n");
        await using var h = new SessionHarness(structureReader: Reader);
        h.Read.Add(h.AliceId, "From: a@example.test\r\n" + deep);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var reply = await h.CommandAsync("a", "FETCH 1 BODY");

        Assert.StartsWith("* 1 FETCH (BODY (", reply[0], StringComparison.Ordinal);
        Assert.True(CountOf(reply[0], "\"MULTIPART\"") == 0);
        Assert.StartsWith("a OK", reply[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Without_a_mime_provider_the_server_answers_the_minimal_structure()
    {
        await using var h = new SessionHarness();
        h.Read.Add(h.AliceId, ImapSessionTests.Mail1);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var reply = await h.CommandAsync("a", "FETCH 1 (ENVELOPE BODYSTRUCTURE)");

        Assert.Equal(
            "* 1 FETCH (ENVELOPE (NIL \"Hello world\" NIL NIL NIL NIL NIL NIL NIL \"<1@x>\") " +
            "BODYSTRUCTURE (\"TEXT\" \"PLAIN\" (\"CHARSET\" \"US-ASCII\") NIL NIL \"7BIT\" 10 1 NIL NIL NIL NIL))",
            reply[0]);
        await h.FinishAsync();
    }

    [Fact]
    public async Task A_reader_that_throws_or_returns_nothing_gives_the_minimal_structure()
    {
        foreach (IImapMessageStructureReader reader in new IImapMessageStructureReader[] { new ThrowingReader(), new NullReader() })
        {
            await using var h = new SessionHarness(structureReader: reader);
            h.Read.Add(h.AliceId, ImapSessionTests.Mail1);
            await h.LoginAsync();
            await h.CommandAsync("s", "SELECT INBOX");

            var reply = await h.CommandAsync("a", "FETCH 1 BODY");
            var after = await h.CommandAsync("b", "NOOP");

            Assert.Equal("* 1 FETCH (BODY (\"TEXT\" \"PLAIN\" (\"CHARSET\" \"US-ASCII\") NIL NIL \"7BIT\" 10 1))", reply[0]);
            Assert.StartsWith("b OK", after[^1], StringComparison.Ordinal);
            await h.FinishAsync();
        }
    }

    [Fact]
    public async Task A_structure_fetch_has_its_own_message_cap_and_does_not_set_seen()
    {
        await using var h = new SessionHarness(ImapListenerOptions.Create(IPAddress.Loopback, 0, maxFetchMessages: 3), structureReader: Reader);
        for (var i = 0; i < 5; i++)
        {
            h.Read.Add(h.AliceId, ImapSessionTests.Mail1);
        }

        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var tooMany = await h.CommandAsync("a", "FETCH 1:5 ENVELOPE");
        var fine = await h.CommandAsync("b", "FETCH 1:3 (FLAGS ENVELOPE)");

        Assert.StartsWith("a NO [LIMIT]", tooMany[^1], StringComparison.Ordinal);
        Assert.Equal(4, fine.Count);
        Assert.All(fine.Take(3), l => Assert.StartsWith("* ", l, StringComparison.Ordinal));
        Assert.All(fine.Take(3), l => Assert.Contains("FLAGS ()", l, StringComparison.Ordinal));
        Assert.Equal(200, ImapListenerOptions.Create(IPAddress.Loopback, 0).MaxFetchStructures);
        Assert.Equal(3, ImapListenerOptions.Create(IPAddress.Loopback, 0, maxFetchMessages: 3).MaxFetchStructures);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Numbered_mime_parts_are_refused_without_the_part_reader_and_a_body_section_still_works_beside_a_structure()
    {
        await using var h = new SessionHarness(structureReader: Reader);
        h.Read.Add(h.AliceId, ImapSessionTests.Mail1);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var part = await h.CommandAsync("a", "FETCH 1 BODY.PEEK[1.MIME]");
        var both = await h.CommandAsync("b", "FETCH 1 (BODY BODY.PEEK[HEADER.FIELDS (SUBJECT)])");

        Assert.StartsWith("a NO [CANNOT]", part[^1], StringComparison.Ordinal);
        Assert.StartsWith("* 1 FETCH (BODY (\"TEXT\" \"PLAIN\"", both[0], StringComparison.Ordinal);
        Assert.Contains("Subject: Hello world", string.Join("\n", both), StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public void The_fetch_parser_expands_the_macros_and_names_the_structure_items()
    {
        Assert.Equal(ImapParseError.None, ImapFetchParser.TryParse("ALL", out var all));
        Assert.Equal(["FLAGS", "INTERNALDATE", "RFC822.SIZE", "ENVELOPE"], all.Select(i => i.Name));
        Assert.Equal(ImapParseError.None, ImapFetchParser.TryParse("FULL", out var full));
        Assert.Equal(["FLAGS", "INTERNALDATE", "RFC822.SIZE", "ENVELOPE", "BODY"], full.Select(i => i.Name));
        Assert.Equal(FetchKind.Structure, full[^1].Kind);
        Assert.Equal(ImapParseError.None, ImapFetchParser.TryParse("(envelope bodystructure body)", out var some));
        Assert.Equal(["ENVELOPE", "BODYSTRUCTURE", "BODY"], some.Select(i => i.Name));
        Assert.Equal(ImapParseError.None, ImapFetchParser.TryParse("BODY[]", out var section));
        Assert.Equal(FetchKind.Body, section[0].Kind);
    }

    [Fact]
    public void Text_never_leaves_a_quote_a_line_end_or_a_non_ascii_byte_unhandled()
    {
        var hostile = new[]
        {
            "plain", string.Empty, "a\"b", "a\\b", "a\\\"b", "x\r\nA1 OK done", "x\ny", "x\ry", "nul\0byte", "{4}\r\nabcd", "tab\there",
            "café", "日本語", "emoji \U0001F600", "lone \ud800 surrogate", "" + (char)0x2028 + "sep", new string('a', 5000), new string('é', 5000),
        };

        foreach (var value in hostile)
        {
            var wire = ImapStructureFormat.Text(value);
            Assert.True(IsAscii(wire), value);
            Assert.DoesNotContain('\r', wire);
            Assert.DoesNotContain('\n', wire);
            Assert.DoesNotContain('\0', wire);
            AssertQuoted(wire);
            AssertQuoted(ImapStructureFormat.Ascii(value));
        }

        Assert.Equal("NIL", ImapStructureFormat.Text(null));
        Assert.Equal("\"a\\\"b\"", ImapStructureFormat.Text("a\"b"));
        Assert.Equal("\"x  A1 OK done\"", ImapStructureFormat.Text("x\r\nA1 OK done"));
        Assert.Equal("\"caf?\"", ImapStructureFormat.Ascii("café"));
        Assert.Equal("Café", Rfc2047.DecodeText(Encoding.ASCII.GetBytes(Unquote(ImapStructureFormat.Text("Café")))));
        Assert.Equal("日本語\U0001F600", Rfc2047.DecodeText(Encoding.ASCII.GetBytes(Unquote(ImapStructureFormat.Text("日本語\U0001F600")))));
    }

    [Fact]
    public void A_huge_or_deep_structure_is_cut_at_the_caps_and_stays_balanced()
    {
        var leaf = new ImapBodyPart("TEXT", "PLAIN", [], null, null, "7BIT", 1, 1, null, null, [], null, []);
        ImapBodyPart tree = leaf;
        for (var i = 0; i < 100; i++)
        {
            tree = new ImapBodyPart("MULTIPART", "MIXED", [], null, null, null, 0, null, null, null, [tree, leaf], null, []);
        }

        var wide = new ImapBodyPart("MULTIPART", "MIXED", [], null, null, null, 0, null, null, null, Enumerable.Repeat(leaf, 1000).ToList(), null, []);

        foreach (var part in new[] { tree, wide })
        {
            var wire = ImapStructureFormat.Structure(part, extended: true);
            AssertWellFormed(wire);
            Assert.True(CountOf(wire, "\"TEXT\"") + CountOf(wire, "\"OCTET-STREAM\"") <= 64 + 1, wire);
        }

        // A multipart with no children and a message/rfc822 with no inner message still write valid bodies.
        var empty = new ImapBodyPart("MULTIPART", "MIXED", [], null, null, null, 0, null, null, null, [], null, []);
        var message = new ImapBodyPart("MESSAGE", "RFC822", [], null, null, "7BIT", 5, 1, null, null, [], null, []);
        Assert.StartsWith("((\"TEXT\" \"PLAIN\"", ImapStructureFormat.Structure(empty, false), StringComparison.Ordinal);
        Assert.Contains("(NIL NIL NIL NIL NIL NIL NIL NIL NIL NIL) (\"TEXT\" \"PLAIN\"", ImapStructureFormat.Structure(message, false), StringComparison.Ordinal);
    }

    // ---- helpers ----

    private static bool IsAscii(string text) => text.All(c => c is >= ' ' and < (char)0x7F);

    private static int CountOf(string text, string needle)
    {
        var count = 0;
        for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static string Between(string text, string start, string end)
    {
        var from = text.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, "missing " + start);
        from += start.Length;
        var to = text.IndexOf(end, from, StringComparison.Ordinal);
        Assert.True(to >= 0, "missing " + end);
        return text[from..to];
    }

    private static string Unquote(string wire)
    {
        AssertQuoted(wire);
        return wire[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);
    }

    /// <summary>The text is one quoted string: starts and ends with a quote, and every inner quote or backslash is escaped.</summary>
    private static void AssertQuoted(string wire)
    {
        Assert.True(wire.Length >= 2 && wire[0] == '"' && wire[^1] == '"', wire);
        for (var i = 1; i < wire.Length - 1; i++)
        {
            if (wire[i] == '\\')
            {
                Assert.True(wire[i + 1] is '"' or '\\' && i + 1 < wire.Length - 1, "bad escape in " + wire);
                i++;
            }
            else
            {
                Assert.NotEqual('"', wire[i]);
            }
        }
    }

    /// <summary>Walks the line as the tokens of RFC 3501: quoted strings close, parentheses balance, and no literal marker appears outside a string.</summary>
    private static void AssertWellFormed(string line)
    {
        var depth = 0;
        var inString = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inString)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inString = false;
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    inString = true;
                    break;
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    Assert.True(depth >= 0, "unbalanced: " + line);
                    break;
                case '{':
                    Assert.Fail("literal marker outside a string: " + line);
                    break;
            }
        }

        Assert.False(inString, "unterminated string: " + line);
        Assert.Equal(0, depth);
    }

    private sealed class ThrowingReader : IImapMessageStructureReader
    {
        public ImapMessageStructure? Read(ReadOnlyMemory<byte> raw) => throw new InvalidOperationException("boom");
    }

    private sealed class NullReader : IImapMessageStructureReader
    {
        public ImapMessageStructure? Read(ReadOnlyMemory<byte> raw) => null;
    }
}
