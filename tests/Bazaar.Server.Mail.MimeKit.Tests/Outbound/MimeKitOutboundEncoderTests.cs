using Bazaar.Server.Mail;
using Bazaar.Server.Mail.MimeKit;
using MimeKit;

namespace Bazaar.Server.Mail.MimeKit.Tests.Outbound;

public sealed class MimeKitOutboundEncoderTests
{
    private static OutboundMail Sample(string key = "k-1") =>
        new(key, new MailboxRef("example.org", "ada"), ["owner@example.net"], "Hello", "Body text");

    [Fact]
    public void From_comes_from_the_server_mailbox_and_footer_is_appended()
    {
        var encoded = new MimeKitOutboundEncoder().Encode(Sample(), "This mail was sent by an AI agent.");

        var message = MimeMessage.Load(new MemoryStream(encoded.Message.ToArray()), TestContext.Current.CancellationToken);
        Assert.Equal("ada@example.org", message.From.Mailboxes.Single().Address);
        Assert.Contains("Body text", encoded.TextBody, StringComparison.Ordinal);
        Assert.EndsWith("This mail was sent by an AI agent.\n", encoded.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public void Message_id_is_stable_for_one_key_and_hides_the_raw_key()
    {
        var encoder = new MimeKitOutboundEncoder();
        var first = encoder.Encode(Sample("k-1"), "footer");
        var second = encoder.Encode(Sample("k-1"), "footer");

        Assert.Equal(first.MessageId, second.MessageId);
        Assert.DoesNotContain("k-1", first.MessageId, StringComparison.Ordinal);
        Assert.EndsWith("@example.org", first.MessageId, StringComparison.Ordinal);
    }

    [Fact]
    public void Encoded_message_carries_the_same_message_id_as_the_receipt()
    {
        var encoded = new MimeKitOutboundEncoder().Encode(Sample(), "footer");

        var message = MimeMessage.Load(new MemoryStream(encoded.Message.ToArray()), TestContext.Current.CancellationToken);
        Assert.Equal(encoded.MessageId, message.MessageId);
    }

    [Fact]
    public void Empty_footer_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new MimeKitOutboundEncoder().Encode(Sample(), "  "));
    }

    [Fact]
    public void Line_breaks_in_subject_are_refused()
    {
        var bad = Sample() with { Subject = "hi\r\nBcc: x@example.net" };
        Assert.Throws<ArgumentException>(() => new MimeKitOutboundEncoder().Encode(bad, "footer"));
    }
}
