using System.Text;
using Bazaar.Server.Mail.BuiltIn.Tests.Support;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Bazaar.Server.Mail.BuiltIn.Tests;

/// <summary>Port 25 behaviour: local recipients only, STARTTLS offered, AUTH never, mail handed to the pipeline sink.</summary>
public class ReceiveListenerTests
{
    private static async Task<SmtpClient> ConnectAsync(ListenerHarness harness, SecureSocketOptions tls = SecureSocketOptions.StartTls)
    {
#pragma warning disable CA5359 // Loopback test with a throwaway self-signed certificate.
        var client = new SmtpClient { ServerCertificateValidationCallback = (_, _, _, _) => true };
#pragma warning restore CA5359
        await client.ConnectAsync("127.0.0.1", harness.Port, tls, TestContext.Current.CancellationToken);
        return client;
    }

    private static MimeMessage Message(string from, string to, string subject = "hello")
    {
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(from));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = subject;
        message.Body = new TextPart("plain") { Text = "body text" };
        return message;
    }

    [Fact]
    public async Task A_message_for_a_local_mailbox_is_handed_to_the_inbound_sink_as_raw_mail_over_starttls()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive);
        using var client = await ConnectAsync(harness);

        await client.SendAsync(Message("someone@elsewhere.example", "Alice@Bazaar.Test"), TestContext.Current.CancellationToken);
        await client.DisconnectAsync(true, TestContext.Current.CancellationToken);

        var raw = Assert.Single(harness.Sink.Inbound);
        Assert.Equal("builtin", raw.BackendId);
        Assert.Equal(new MailboxRef("bazaar.test", "alice"), raw.Mailbox);
        Assert.Contains("body text", Encoding.UTF8.GetString(raw.Bytes.Span), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_message_for_two_mailboxes_is_handed_over_once_per_mailbox()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive);
        using var client = await ConnectAsync(harness);
        var message = Message("someone@elsewhere.example", "alice@bazaar.test");
        message.To.Add(MailboxAddress.Parse("bob@bazaar.test"));

        await client.SendAsync(message, TestContext.Current.CancellationToken);

        Assert.Equal(["alice", "bob"], harness.Sink.Inbound.Select(m => m.Mailbox.LocalPart).Order().ToArray());
    }

    [Theory]
    [InlineData("nobody@bazaar.test")] // right domain, no such mailbox
    [InlineData("alice@other.example")] // not our domain: this is the open relay probe
    [InlineData("carol@retired.test")] // a mailbox whose domain is not a builtin_server domain
    [InlineData("alice@bazaar.test.evil.example")] // look-alike domain
    public async Task A_recipient_that_is_not_a_local_mailbox_gets_550_at_rcpt_so_the_server_is_not_an_open_relay(string recipient)
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive);
        using var client = await ConnectAsync(harness);

        var ex = await Assert.ThrowsAsync<SmtpCommandException>(() =>
            client.SendAsync(Message("someone@elsewhere.example", recipient), TestContext.Current.CancellationToken));

        Assert.Equal(SmtpStatusCode.MailboxUnavailable, ex.StatusCode);
        Assert.Empty(harness.Sink.Inbound);
        Assert.Empty(harness.Sink.Outbound);
    }

    [Fact]
    public async Task A_closed_mailbox_gets_550()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive, configure: h => h.Store.Add("bazaar.test", "gone", activeMailbox: false));
        using var client = await ConnectAsync(harness);

        var ex = await Assert.ThrowsAsync<SmtpCommandException>(() =>
            client.SendAsync(Message("a@elsewhere.example", "gone@bazaar.test"), TestContext.Current.CancellationToken));

        Assert.Equal(SmtpStatusCode.MailboxUnavailable, ex.StatusCode);
    }

    [Fact]
    public async Task A_store_failure_is_a_temporary_failure_never_an_accept()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive);
        harness.Store.Throws = true;
        using var client = await ConnectAsync(harness);

        var ex = await Assert.ThrowsAsync<SmtpCommandException>(() =>
            client.SendAsync(Message("a@elsewhere.example", "alice@bazaar.test"), TestContext.Current.CancellationToken));

        Assert.Equal(451, (int)ex.StatusCode);
        Assert.Empty(harness.Sink.Inbound);
    }

    [Fact]
    public async Task Starttls_is_offered_and_auth_never_is_even_after_tls()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive);
        using var client = await ConnectAsync(harness);

        Assert.True(client.IsSecure);
        Assert.Empty(client.AuthenticationMechanisms);
    }

    [Fact]
    public async Task Starttls_is_advertised_before_tls()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive);
        using var raw = await harness.ConnectRawAsync();
        await raw.ReadAsync();

        var ehlo = await raw.SendAsync("EHLO client.example\r\n");

        Assert.Contains("STARTTLS", ehlo, StringComparison.Ordinal);
        Assert.DoesNotContain("AUTH", ehlo, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("AUTH PLAIN AHVzZXIAcGFzcw==\r\n")]
    [InlineData("AUTH LOGIN\r\n")]
    public async Task An_auth_command_on_port_25_is_refused_in_the_clear_and_the_authenticator_is_never_asked(string command)
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive);
        using var raw = await harness.ConnectRawAsync();
        await raw.ReadAsync();
        await raw.SendAsync("EHLO client.example\r\n");

        var reply = await raw.SendAsync(command);

        Assert.StartsWith("5", reply, StringComparison.Ordinal);
        Assert.Empty(harness.Authenticator.Remotes);
    }

    [Fact]
    public async Task The_proxy_command_is_refused()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive);
        using var raw = await harness.ConnectRawAsync();
        await raw.ReadAsync();

        var reply = await raw.SendAsync("PROXY TCP4 1.2.3.4 5.6.7.8 1111 2222\r\n");

        Assert.StartsWith("5", reply, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pipeline_that_defers_makes_the_sender_retry_with_451()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive);
        harness.Sink.Answer = MailHandOverResult.Temporary;
        using var client = await ConnectAsync(harness);

        var ex = await Assert.ThrowsAsync<SmtpCommandException>(() =>
            client.SendAsync(Message("a@elsewhere.example", "alice@bazaar.test"), TestContext.Current.CancellationToken));

        Assert.Equal(451, (int)ex.StatusCode);
    }

    [Fact]
    public async Task A_message_over_the_size_cap_is_refused_with_552()
    {
        await using var harness = await ListenerHarness.StartAsync(
            MailListenerRole.Receive,
            role => BuiltInListenerOptions.Create(role, System.Net.IPAddress.Loopback, 0, 20 * 1024));
        using var client = await ConnectAsync(harness);
        var message = Message("a@elsewhere.example", "alice@bazaar.test");
        message.Body = new TextPart("plain") { Text = string.Join("\r\n", Enumerable.Repeat(new string('x', 100), 400)) };

        var ex = await Assert.ThrowsAsync<SmtpCommandException>(() => client.SendAsync(message, TestContext.Current.CancellationToken));

        Assert.Equal(552, (int)ex.StatusCode);
        Assert.Empty(harness.Sink.Inbound);
    }
}
