using System.Text;
using Bazaar.Server.Mail.BuiltIn;
using Bazaar.Server.Mail.MimeKit.Imap;
using Bazaar.Server.Mail.Parsing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mail.MimeKit.Tests;

/// <summary>The MimeKit reader behind the built-in IMAP server's numbered-part FETCH (doc 22, IMAP as built).</summary>
public sealed class MimeKitImapPartReaderTests
{
    private const string _nested =
        "Subject: top\n" +
        "Content-Type: multipart/mixed; boundary=\"o\"\n\n" +
        "--o\nContent-Type: multipart/alternative; boundary=\"a\"\n\n" +
        "--a\nContent-Type: text/plain\n\none\n" +
        "--a\nContent-Type: text/html\n\n<b>two</b>\n" +
        "--a--\n" +
        "--o\nContent-Type: application/octet-stream\nContent-Transfer-Encoding: base64\n\nAAEC\n" +
        "--o\nContent-Type: message/rfc822\n\n" +
        "Subject: inner\nContent-Type: multipart/mixed; boundary=\"i\"\n\n" +
        "--i\nContent-Type: text/plain\n\nthree\n" +
        "--i\nContent-Type: multipart/mixed; boundary=\"j\"\n\n--j\nContent-Type: text/plain\n\nfour\n--j--\n" +
        "--i--\n" +
        "--o\nContent-Type: message/rfc822\n\nSubject: solo\nContent-Type: text/plain\n\nfive\n" +
        "--o--\n";

    private static byte[] Crlf(string text) => Encoding.UTF8.GetBytes(text.Replace("\n", "\r\n", StringComparison.Ordinal));

    private static string Cut(byte[] raw, ImapByteRange range) => Encoding.UTF8.GetString(raw, range.Offset, range.Length);

    /// <summary>The dotted numbers BODYSTRUCTURE implies for a body: multipart children, and the body of an rfc822 part numbered like a message body.</summary>
    private static void Numbers(ImapBodyPart part, string path, List<(string Path, ImapBodyPart Part)> result)
    {
        result.Add((path, part));
        if (part.Type == "MULTIPART")
        {
            for (var i = 0; i < part.Children.Count; i++)
            {
                Numbers(part.Children[i], path + "." + (i + 1), result);
            }
        }
        else if (part.Body is { } inner)
        {
            Container(inner, path, result);
        }
    }

    private static void Container(ImapBodyPart body, string prefix, List<(string Path, ImapBodyPart Part)> result)
    {
        if (body.Type == "MULTIPART")
        {
            // The body's own multipart has no number; its children do.
            for (var i = 0; i < body.Children.Count; i++)
            {
                Numbers(body.Children[i], (prefix.Length == 0 ? string.Empty : prefix + ".") + (i + 1), result);
            }
        }
        else
        {
            Numbers(body, (prefix.Length == 0 ? string.Empty : prefix + ".") + "1", result);
        }
    }

    [Fact]
    public void The_part_numbers_are_the_ones_of_the_body_structure()
    {
        var raw = Crlf(_nested);
        var structure = new MimeKitImapStructureReader().Read(raw)!;
        var map = new MimeKitImapPartReader().Read(raw)!;

        var expected = new List<(string Path, ImapBodyPart Part)>();
        Container(structure.Body, string.Empty, expected);

        Assert.Equal(expected.Select(e => e.Path).Order(StringComparer.Ordinal), map.Parts.Keys.Order(StringComparer.Ordinal));
        foreach (var (path, part) in expected)
        {
            var mime = Cut(raw, map.Parts[path].Mime);
            var type = part.Type == "MULTIPART" ? "multipart/" : part.Type.ToLowerInvariant() + "/";
            Assert.Contains("content-type: " + type + part.Subtype.ToLowerInvariant(), mime.ToLowerInvariant(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Ranges_are_the_stored_bytes_of_each_piece()
    {
        var raw = Crlf(_nested);
        var map = new MimeKitImapPartReader().Read(raw)!;

        Assert.Equal("one", Cut(raw, map.Parts["1.1"].Body));
        Assert.Equal("Content-Type: text/plain\r\n\r\n", Cut(raw, map.Parts["1.1"].Mime));
        Assert.Equal("<b>two</b>", Cut(raw, map.Parts["1.2"].Body));
        Assert.Equal("AAEC", Cut(raw, map.Parts["2"].Body));
        Assert.StartsWith("--a\r\n", Cut(raw, map.Parts["1"].Body), StringComparison.Ordinal);
        Assert.EndsWith("--a--", Cut(raw, map.Parts["1"].Body), StringComparison.Ordinal);
        Assert.Equal("Subject: inner\r\nContent-Type: multipart/mixed; boundary=\"i\"\r\n\r\n", Cut(raw, map.Parts["3"].Header!.Value));
        Assert.StartsWith("--i\r\n", Cut(raw, map.Parts["3"].Text!.Value), StringComparison.Ordinal);
        Assert.Equal("three", Cut(raw, map.Parts["3.1"].Body));
        Assert.Equal("four", Cut(raw, map.Parts["3.2.1"].Body));
        Assert.Equal("five", Cut(raw, map.Parts["4.1"].Body));
        Assert.Equal("Subject: solo\r\nContent-Type: text/plain\r\n\r\n", Cut(raw, map.Parts["4.1"].Mime));
        Assert.Null(map.Parts["2"].Header);
        Assert.Null(map.Parts["1.1"].Text);
    }

    [Fact]
    public void Bare_lf_lines_and_an_unterminated_multipart_are_cut_as_stored()
    {
        var raw = Encoding.UTF8.GetBytes("Content-Type: multipart/mixed; boundary=b\n\n--b\nContent-Type: text/plain\n\nlf only\n--b\n\nno headers\n--b\nContent-Type: text/plain\n\ncut off");

        var map = new MimeKitImapPartReader().Read(raw)!;

        Assert.Equal("lf only", Cut(raw, map.Parts["1"].Body));
        Assert.Equal("no headers", Cut(raw, map.Parts["2"].Body));
        Assert.Equal("\n", Cut(raw, map.Parts["2"].Mime));
        Assert.Equal("cut off", Cut(raw, map.Parts["3"].Body));
    }

    [Fact]
    public void A_single_part_message_is_part_one_and_a_part_with_no_delimiter_match_gets_no_children()
    {
        var single = Crlf("Subject: s\n\nbody text\n");
        var map = new MimeKitImapPartReader().Read(single)!;
        Assert.Equal("body text\r\n", Cut(single, map.Parts["1"].Body));
        Assert.Equal("Subject: s\r\n\r\n", Cut(single, map.Parts["1"].Mime));

        // A multipart header whose body holds no delimiter: nothing to number, but never an exception.
        var empty = new MimeKitImapPartReader().Read(Crlf("Content-Type: multipart/mixed; boundary=zz\n\njust text\n"))!;
        Assert.DoesNotContain(empty.Parts.Keys, k => k.StartsWith('1'));
    }

    [Fact]
    public void Returns_null_over_the_limits_and_never_throws()
    {
        var reader = new MimeKitImapPartReader(new MailLimits { MaxMessageBytes = 200, MaxDepth = 3, MaxParts = 4 });
        var big = Crlf("Subject: s\n\n" + new string('x', 400));
        var wide = new StringBuilder("MIME-Version: 1.0\nContent-Type: multipart/mixed; boundary=\"w\"\n\n");
        for (var i = 0; i < 8; i++)
        {
            wide.Append("--w\nContent-Type: text/plain\n\nx\n");
        }

        wide.Append("--w--\n");
        var deep = new StringBuilder("MIME-Version: 1.0\n");
        for (var i = 0; i < 6; i++)
        {
            deep.Append("Content-Type: multipart/mixed; boundary=\"d").Append(i).Append("\"\n\n--d").Append(i).Append('\n');
        }

        deep.Append("Content-Type: text/plain\n\nx\n");

        Assert.Null(reader.Read(big));
        Assert.Null(reader.Read(Crlf(wide.ToString())));
        Assert.Null(reader.Read(Crlf(deep.ToString())));

        var open = new MimeKitImapPartReader();
        var random = new Random(11);
        for (var i = 0; i < 300; i++)
        {
            var junk = new byte[random.Next(0, 800)];
            random.NextBytes(junk);
            var map = open.Read(junk);
            AssertInside(map, junk.Length);
        }

        _ = open.Read(ReadOnlyMemory<byte>.Empty);
    }

    [Fact]
    public void Every_range_of_a_mutated_message_stays_inside_the_message()
    {
        var reader = new MimeKitImapPartReader();
        var original = Crlf(_nested);
        var random = new Random(3);
        for (var i = 0; i < 400; i++)
        {
            var copy = (byte[])original.Clone();
            for (var k = 0; k < 4; k++)
            {
                copy[random.Next(copy.Length)] = (byte)random.Next(32, 127);
            }

            AssertInside(reader.Read(copy.AsMemory(0, random.Next(copy.Length / 2, copy.Length))), copy.Length);
        }
    }

    private static void AssertInside(ImapPartMap? map, int length)
    {
        foreach (var ranges in map?.Parts.Values ?? [])
        {
            foreach (var range in new[] { ranges.Mime, ranges.Body, ranges.Header ?? default, ranges.Text ?? default })
            {
                Assert.InRange(range.Offset, 0, length);
                Assert.InRange(range.Length, 0, length - range.Offset);
            }
        }
    }

    [Fact]
    public void Registration_resolves_the_part_reader_for_the_built_in_server()
    {
        using var provider = new ServiceCollection().AddBazaarMailMimeKit().BuildServiceProvider();

        Assert.IsType<MimeKitImapPartReader>(provider.GetRequiredService<IImapMessagePartReader>());
    }
}
