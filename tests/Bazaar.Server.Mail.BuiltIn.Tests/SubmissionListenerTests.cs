using System.Text;
using Bazaar.Server.Mail.BuiltIn.Tests.Support;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Bazaar.Server.Mail.BuiltIn.Tests;

/// <summary>Port 587 behaviour: TLS first, login through the authenticator, From forced, no Bazaar-to-Bazaar relay.</summary>
public class SubmissionListenerTests
{
    private static readonly MailboxRef _alice = new("bazaar.test", "alice");

    private static async Task<string> SecretFor(ListenerHarness harness, MailboxRef mailbox) =>
        (await harness.Authenticator.IssueAsync(mailbox, "test", TestContext.Current.CancellationToken)).Secret;

    private static async Task<SmtpClient> LoginAsync(ListenerHarness harness, string secret, string user = "alice@bazaar.test")
    {
#pragma warning disable CA5359 // Loopback test with a throwaway self-signed certificate.
        var client = new SmtpClient { ServerCertificateValidationCallback = (_, _, _, _) => true };
#pragma warning restore CA5359
        await client.ConnectAsync("127.0.0.1", harness.Port, SecureSocketOptions.StartTls, TestContext.Current.CancellationToken);
        await client.AuthenticateAsync(user, secret, TestContext.Current.CancellationToken);
        return client;
    }

    private static MimeMessage Message(string from, string to)
    {
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(from));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = "outbound";
        message.Body = new TextPart("plain") { Text = "plain words" };
        return message;
    }

    /// <summary>Connects raw, upgrades to TLS and greets again, so the next line is the first one after the handshake.</summary>
    private static async Task<RawClient> RawTlsAsync(ListenerHarness harness)
    {
        var raw = await harness.ConnectRawAsync();
        await raw.ReadAsync();
        await raw.SendAsync("EHLO client.example\r\n");
        Assert.StartsWith("220", await raw.SendAsync("STARTTLS\r\n"), StringComparison.Ordinal);
        await raw.UpgradeToTlsAsync();
        await raw.SendAsync("EHLO client.example\r\n");
        return raw;
    }

    private static string PlainLogin(string user, string secret) =>
        "AUTH PLAIN " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"\0{user}\0{secret}")) + "\r\n";

    [Fact]
    public async Task Before_tls_there_is_no_auth_and_nothing_but_the_greeting_and_starttls_works()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Submission);
        using var raw = await harness.ConnectRawAsync();
        await raw.ReadAsync();

        var ehlo = await raw.SendAsync("EHLO client.example\r\n");
        var auth = await raw.SendAsync("AUTH PLAIN AGFsaWNlQGJhemFhci50ZXN0AHNlY3JldA==\r\n");
        var mail = await raw.SendAsync("MAIL FROM:<alice@bazaar.test>\r\n");

        Assert.Contains("STARTTLS", ehlo, StringComparison.Ordinal);
        Assert.DoesNotContain("AUTH", ehlo, StringComparison.Ordinal);
        Assert.True(auth.StartsWith('5'), "AUTH reply: " + auth);
        Assert.True(mail.StartsWith("530", StringComparison.Ordinal), "MAIL reply: " + mail);
        Assert.Empty(harness.Authenticator.Remotes);
    }

    [Fact]
    public async Task After_tls_auth_is_offered_and_a_valid_login_sends_with_from_forced_to_the_mailbox()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Submission);
        var secret = await SecretFor(harness, _alice);
        using var client = await LoginAsync(harness, secret);

        await client.SendAsync(Message("alice@bazaar.test", "friend@elsewhere.example"), TestContext.Current.CancellationToken);

        var outbound = Assert.Single(harness.Sink.Outbound);
        Assert.Equal(_alice, outbound.From);
        Assert.Equal(["friend@elsewhere.example"], outbound.To);
        Assert.Equal("outbound", outbound.Subject);
        Assert.Contains("plain words", outbound.TextBody, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(outbound.Key));
        Assert.Single(harness.Authenticator.Remotes);
        Assert.NotNull(harness.Authenticator.Remotes.Single());
    }

    [Fact]
    public async Task A_forged_from_header_never_leaves_because_the_message_is_rebuilt_from_the_authenticated_mailbox()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Submission);
        var secret = await SecretFor(harness, _alice);
        using var client = await LoginAsync(harness, secret);
        var forged = Message("ceo@bazaar.test", "friend@elsewhere.example");

        // The envelope sender is alice (MailKit takes it from Sender or the first From; set it explicitly), the header says otherwise.
        forged.Sender = MailboxAddress.Parse("alice@bazaar.test");
        await client.SendAsync(forged, TestContext.Current.CancellationToken);

        Assert.Equal(_alice, Assert.Single(harness.Sink.Outbound).From);
    }

    [Fact]
    public async Task An_envelope_sender_that_is_not_the_authenticated_mailbox_is_refused_with_553()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Submission);
        var secret = await SecretFor(harness, _alice);
        using var client = await LoginAsync(harness, secret);

        var ex = await Assert.ThrowsAsync<SmtpCommandException>(() =>
            client.SendAsync(Message("bob@bazaar.test", "friend@elsewhere.example"), TestContext.Current.CancellationToken));

        Assert.Equal(553, (int)ex.StatusCode);
        Assert.Empty(harness.Sink.Outbound);
    }

    [Theory]
    [InlineData("bob@bazaar.test")] // another Bazaar mailbox on a builtin domain
    [InlineData("alice@bazaar.test")] // its own address
    [InlineData("carol@retired.test")] // a Bazaar mailbox whose domain is not served here
    public async Task Mail_between_two_bazaar_addresses_is_refused_with_550(string recipient)
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Submission);
        var secret = await SecretFor(harness, _alice);
        using var client = await LoginAsync(harness, secret);

        var ex = await Assert.ThrowsAsync<SmtpCommandException>(() =>
            client.SendAsync(Message("alice@bazaar.test", recipient), TestContext.Current.CancellationToken));

        Assert.Equal(550, (int)ex.StatusCode);
        Assert.Empty(harness.Sink.Outbound);
    }

    [Fact]
    public async Task A_wrong_secret_a_revoked_credential_and_an_unknown_mailbox_are_denied_the_same_way()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Submission);
        var issued = await harness.Authenticator.IssueAsync(_alice, "t", TestContext.Current.CancellationToken);
        var revoked = await harness.Authenticator.IssueAsync(_alice, "t2", TestContext.Current.CancellationToken);
        Assert.True(await harness.Authenticator.RevokeAsync(revoked.CredentialId, TestContext.Current.CancellationToken));
        var replies = new List<string>();

        foreach (var (user, secret) in new[] { ("alice@bazaar.test", "wrong"), ("alice@bazaar.test", revoked.Secret), ("nobody@bazaar.test", issued.Secret) })
        {
            using var raw = await RawTlsAsync(harness);
            replies.Add(await raw.SendAsync(PlainLogin(user, secret)));
        }

        Assert.All(replies, reply => Assert.StartsWith("535", reply, StringComparison.Ordinal));
        Assert.Single(replies.Distinct());
    }

    [Fact]
    public async Task A_credential_for_a_mailbox_that_is_not_served_here_cannot_log_in()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Submission);
        var carol = new MailboxRef("retired.test", "carol");
        var secret = await SecretFor(harness, carol);
        using var raw = await RawTlsAsync(harness);

        var reply = await raw.SendAsync(PlainLogin("carol@retired.test", secret));

        Assert.StartsWith("535", reply, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Five_failed_logins_on_one_connection_close_it()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Submission);
        using var raw = await RawTlsAsync(harness);

        for (var attempt = 1; attempt <= 4; attempt++)
        {
            Assert.StartsWith("535", await raw.SendAsync(PlainLogin("alice@bazaar.test", "wrong" + attempt)), StringComparison.Ordinal);
        }

        await raw.WriteAsync(Encoding.ASCII.GetBytes(PlainLogin("alice@bazaar.test", "wrong5")));
        Assert.True(await raw.IsClosedAsync());
    }

    [Fact]
    public async Task An_address_that_failed_too_often_in_the_hour_is_refused_even_with_the_right_secret_until_the_window_passes()
    {
        await using var harness = await ListenerHarness.StartAsync(
            MailListenerRole.Submission,
            role => BuiltInListenerOptions.Create(role, System.Net.IPAddress.Loopback, 0, 1024 * 1024, authFailuresPerIpPerHour: 3));
        var secret = await SecretFor(harness, _alice);
        for (var i = 0; i < 3; i++)
        {
            using var failing = await RawTlsAsync(harness);
            Assert.StartsWith("535", await failing.SendAsync(PlainLogin("alice@bazaar.test", "wrong")), StringComparison.Ordinal);
        }

        using (var blocked = await RawTlsAsync(harness))
        {
            Assert.StartsWith("535", await blocked.SendAsync(PlainLogin("alice@bazaar.test", secret)), StringComparison.Ordinal);
        }

        harness.Clock.Advance(TimeSpan.FromMinutes(59));
        using (var stillBlocked = await RawTlsAsync(harness))
        {
            Assert.StartsWith("535", await stillBlocked.SendAsync(PlainLogin("alice@bazaar.test", secret)), StringComparison.Ordinal);
        }

        harness.Clock.Advance(TimeSpan.FromMinutes(2));
        using var allowed = await RawTlsAsync(harness);
        Assert.StartsWith("235", await allowed.SendAsync(PlainLogin("alice@bazaar.test", secret)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_blocked_address_is_not_even_asked_to_authenticate()
    {
        await using var harness = await ListenerHarness.StartAsync(
            MailListenerRole.Submission,
            role => BuiltInListenerOptions.Create(role, System.Net.IPAddress.Loopback, 0, 1024 * 1024, authFailuresPerIpPerHour: 2));
        for (var i = 0; i < 2; i++)
        {
            using var failing = await RawTlsAsync(harness);
            await failing.SendAsync(PlainLogin("alice@bazaar.test", "wrong"));
        }

        var before = harness.Authenticator.Remotes.Count;
        using var blocked = await RawTlsAsync(harness);
        await blocked.SendAsync(PlainLogin("alice@bazaar.test", "wrong"));

        Assert.Equal(before, harness.Authenticator.Remotes.Count);
    }

    [Fact]
    public async Task With_the_fail_closed_default_authenticator_nobody_can_log_in()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Submission);
        var deny = new DenyAllMailboxAuthenticator();
        using var raw = await RawTlsAsync(harness);

        Assert.False((await deny.VerifyAsync(new MailboxAuthAttempt("alice@bazaar.test", "x", null), TestContext.Current.CancellationToken)).Succeeded);
        await Assert.ThrowsAsync<MailboxAuthenticatorUnavailableException>(() => deny.IssueAsync(_alice, "x", TestContext.Current.CancellationToken));
        Assert.False(await deny.RevokeAsync(Guid.NewGuid(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_message_with_an_attachment_is_refused_not_silently_stripped()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Submission);
        var secret = await SecretFor(harness, _alice);
        using var client = await LoginAsync(harness, secret);
        var message = Message("alice@bazaar.test", "friend@elsewhere.example");
        var body = new Multipart("mixed") { new TextPart("plain") { Text = "see attached" } };
        body.Add(new MimePart("application", "octet-stream") { Content = new MimeContent(new MemoryStream([1, 2, 3])), FileName = "a.bin" });
        message.Body = body;

        var ex = await Assert.ThrowsAsync<SmtpCommandException>(() => client.SendAsync(message, TestContext.Current.CancellationToken));

        Assert.Equal(554, (int)ex.StatusCode);
        Assert.Empty(harness.Sink.Outbound);
    }

    [Fact]
    public async Task Without_a_parser_or_an_outbound_path_a_submission_waits_with_451()
    {
        await using var noParser = await ListenerHarness.StartAsync(MailListenerRole.Submission, withParser: false);
        var secret = await SecretFor(noParser, _alice);
        using (var client = await LoginAsync(noParser, secret))
        {
            var ex = await Assert.ThrowsAsync<SmtpCommandException>(() =>
                client.SendAsync(Message("alice@bazaar.test", "f@elsewhere.example"), TestContext.Current.CancellationToken));
            Assert.Equal(451, (int)ex.StatusCode);
        }

        await using var deferring = await ListenerHarness.StartAsync(MailListenerRole.Submission);
        deferring.Sink.Answer = MailHandOverResult.Temporary;
        var secret2 = await SecretFor(deferring, _alice);
        using var client2 = await LoginAsync(deferring, secret2);
        var ex2 = await Assert.ThrowsAsync<SmtpCommandException>(() =>
            client2.SendAsync(Message("alice@bazaar.test", "f@elsewhere.example"), TestContext.Current.CancellationToken));
        Assert.Equal(451, (int)ex2.StatusCode);
    }

    [Fact]
    public async Task Plaintext_pipelined_behind_starttls_is_discarded_and_never_runs()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Submission);
        using var raw = await harness.ConnectRawAsync();
        await raw.ReadAsync();
        await raw.SendAsync("EHLO client.example\r\n");

        // STARTTLS and QUIT in one write: QUIT must be dropped. If it ran, in the clear or after the handshake, the connection would end.
        await raw.WriteAsync(Encoding.ASCII.GetBytes("STARTTLS\r\nQUIT\r\n"));
        var reply = await raw.ReadAsync();
        await raw.UpgradeToTlsAsync();
        var afterTls = await raw.SendAsync("NOOP\r\n");

        Assert.StartsWith("220", reply, StringComparison.Ordinal);
        Assert.DoesNotContain("221", reply, StringComparison.Ordinal);
        Assert.True(afterTls.StartsWith("250", StringComparison.Ordinal), "after TLS: " + afterTls);
    }
}
