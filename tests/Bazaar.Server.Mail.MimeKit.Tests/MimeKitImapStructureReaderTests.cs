using System.Text;
using Bazaar.Server.Mail.BuiltIn;
using Bazaar.Server.Mail.MimeKit.Imap;
using Bazaar.Server.Mail.Parsing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mail.MimeKit.Tests;

/// <summary>The MimeKit reader behind the built-in IMAP server's ENVELOPE and BODYSTRUCTURE (doc 22, IMAP as built).</summary>
public sealed class MimeKitImapStructureReaderTests
{
    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text.Replace("\n", "\r\n", StringComparison.Ordinal));

    [Fact]
    public void Reads_the_envelope_with_decoded_names_and_defaults_for_missing_fields()
    {
        var structure = new MimeKitImapStructureReader().Read(Bytes(
            "From: =?utf-8?B?Wm/DqyBNw7xsbGVy?= <zoe@example.test>\nTo: a@b.test\nSubject: =?utf-8?B?SGVsbG8gV8O2cmxk?=\nMessage-ID: <m@x>\n\nhi\n"));

        Assert.NotNull(structure);
        var envelope = structure.Envelope;
        Assert.Equal("Hello Wörld", envelope.Subject);
        Assert.Equal(new ImapAddress("Zoë Müller", null, "zoe", "example.test"), Assert.Single(envelope.From));
        Assert.Equal(new ImapAddress(null, null, "a", "b.test"), Assert.Single(envelope.To));
        Assert.Null(envelope.Date);
        Assert.Empty(envelope.Cc);
        Assert.Equal("<m@x>", envelope.MessageId);
        Assert.Equal("TEXT", structure.Body.Type);
    }

    [Fact]
    public void Reads_a_multipart_tree_with_sizes_lines_and_the_attachment_disposition()
    {
        var structure = new MimeKitImapStructureReader().Read(Bytes(
            "Subject: s\nMIME-Version: 1.0\nContent-Type: multipart/mixed; boundary=\"b\"\n\n" +
            "--b\nContent-Type: multipart/alternative; boundary=\"a\"\n\n" +
            "--a\nContent-Type: text/plain; charset=utf-8\n\none\ntwo\n--a\nContent-Type: text/html\n\n<p>x</p>\n--a--\n" +
            "--b\nContent-Type: application/zip\nContent-Disposition: attachment; filename=z.zip\nContent-Transfer-Encoding: base64\n\nUEsDBA==\n--b--\n"));

        Assert.NotNull(structure);
        var mixed = structure.Body;
        Assert.Equal(("MULTIPART", "MIXED"), (mixed.Type, mixed.Subtype));
        Assert.Equal(2, mixed.Children.Count);
        var alternative = mixed.Children[0];
        Assert.Equal(["PLAIN", "HTML"], alternative.Children.Select(c => c.Subtype));
        Assert.Equal(2, alternative.Children[0].Lines);
        Assert.Equal(8, alternative.Children[0].Size);
        var zip = mixed.Children[1];
        Assert.Equal("BASE64", zip.Encoding);
        Assert.Equal(8, zip.Size);
        Assert.Equal("attachment", zip.Disposition);
        Assert.Equal(new ImapParameter("filename", "z.zip"), Assert.Single(zip.DispositionParameters));
    }

    [Fact]
    public void Reads_a_nested_rfc822_part_with_its_own_envelope_and_body()
    {
        var structure = new MimeKitImapStructureReader().Read(Bytes(
            "Subject: outer\nMIME-Version: 1.0\nContent-Type: multipart/mixed; boundary=\"b\"\n\n" +
            "--b\nContent-Type: message/rfc822\n\nSubject: inner\nFrom: x@y.test\nContent-Type: text/plain\n\ninner\n--b--\n"));

        var inner = Assert.Single(structure!.Body.Children);
        Assert.Equal(("MESSAGE", "RFC822"), (inner.Type, inner.Subtype));
        Assert.Equal("inner", inner.Envelope!.Subject);
        Assert.Equal("TEXT", inner.Body!.Type);
        Assert.True(inner.Size > 0);
    }

    [Fact]
    public void Returns_null_over_the_limits_and_never_throws()
    {
        var reader = new MimeKitImapStructureReader(new MailLimits { MaxMessageBytes = 200, MaxDepth = 3, MaxParts = 4 });
        var big = Bytes("Subject: s\n\n" + new string('x', 400));
        var deep = new StringBuilder("Subject: s\nMIME-Version: 1.0\n");
        for (var i = 0; i < 6; i++)
        {
            deep.Append("Content-Type: multipart/mixed; boundary=\"d").Append(i).Append("\"\n\n--d").Append(i).Append('\n');
        }

        deep.Append("Content-Type: text/plain\n\nx\n");
        var wide = new StringBuilder("MIME-Version: 1.0\nContent-Type: multipart/mixed; boundary=\"w\"\n\n");
        for (var i = 0; i < 8; i++)
        {
            wide.Append("--w\nContent-Type: text/plain\n\nx\n");
        }

        wide.Append("--w--\n");

        Assert.Null(reader.Read(big));
        Assert.Null(reader.Read(Bytes(deep.ToString())));
        Assert.Null(reader.Read(Bytes(wide.ToString())));

        var open = new MimeKitImapStructureReader();
        var random = new Random(7);
        for (var i = 0; i < 200; i++)
        {
            var junk = new byte[random.Next(0, 600)];
            random.NextBytes(junk);
            _ = open.Read(junk);
        }

        _ = open.Read(ReadOnlyMemory<byte>.Empty); // null or a structure; the point is that it returns
    }

    [Fact]
    public void Registration_resolves_the_reader_for_the_built_in_server()
    {
        using var provider = new ServiceCollection().AddBazaarMailMimeKit().BuildServiceProvider();

        Assert.IsType<MimeKitImapStructureReader>(provider.GetRequiredService<IImapMessageStructureReader>());
    }
}
