using System.Net;
using System.Net.Sockets;
using System.Text;
using Bazaar.Server.Mail.BuiltIn.Tests.Support;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;

namespace Bazaar.Server.Mail.BuiltIn.Tests;

/// <summary>The IMAP listener over real TLS on loopback, with MailKit's ImapClient as the real client (doc 22, WP9 tests).</summary>
public class ImapListenerTests
{
    private static async Task<ImapClient> ConnectAsync(ImapListenerHarness h, string secret, string local = "alice")
    {
        var client = new ImapClient();
#pragma warning disable CA5359 // Loopback test with a throwaway self-signed certificate.
        client.ServerCertificateValidationCallback = (_, _, _, _) => true;
#pragma warning restore CA5359
        await client.ConnectAsync("localhost", h.Port, SecureSocketOptions.SslOnConnect, TestContext.Current.CancellationToken);
        await client.AuthenticateAsync($"{local}@{SessionHarness.Domain}", secret, TestContext.Current.CancellationToken);
        return client;
    }

    [Fact]
    public async Task Mailkit_can_log_in_list_fetch_set_flags_and_expunge()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = new ImapListenerHarness();
        var first = h.Read.Add(h.AliceId, ImapSessionTests.Mail1);
        var second = h.Read.Add(h.AliceId, ImapSessionTests.Mail2);
        h.Read.Add(h.AliceId, "From: x@y.test\r\nSubject: SECRET held\r\n\r\nheld\r\n", state: "held");
        var secret = await h.SecretAsync("alice");

        using var client = await ConnectAsync(h, secret);

        Assert.True(client.IsAuthenticated);
        Assert.Contains("IDLE", client.Capabilities.Names);
        Assert.DoesNotContain("STARTTLS", client.Capabilities.Names);

        var folders = await client.GetFoldersAsync(client.PersonalNamespaces[0], cancellationToken: ct);
        Assert.Contains(folders, f => f.Name == "Sent");

        var inbox = client.Inbox;
        await inbox.OpenAsync(FolderAccess.ReadWrite, ct);
        Assert.Equal(2, inbox.Count);
        Assert.Equal((uint)(second + 2), inbox.UidNext!.Value.Id); // the held message took UID 3

        var uids = await inbox.SearchAsync(MailKit.Search.SearchQuery.All, ct);
        Assert.Equal(2, uids.Count);
        var message = await inbox.GetMessageAsync(uids[0], ct);
        Assert.Equal("Hello world", message.Subject);
        Assert.Contains("Body one", message.TextBody, StringComparison.Ordinal);

        var subjectHits = await inbox.SearchAsync(MailKit.Search.SearchQuery.SubjectContains("invoice"), ct);
        Assert.Single(subjectHits);

        await inbox.AddFlagsAsync(uids[0], MessageFlags.Deleted | MessageFlags.Flagged, true, ct);
        Assert.Equal(MailMarks.Deleted | MailMarks.Flagged, h.Read.FlagsOf(h.AliceId, first));

        await inbox.ExpungeAsync(ct);
        Assert.Equal(1, inbox.Count);
        Assert.True(h.Read.IsExpunged(h.AliceId, first));
        Assert.False(h.Read.IsExpunged(h.AliceId, second));

        var remaining = await inbox.SearchAsync(MailKit.Search.SearchQuery.All, ct);
        Assert.Equal([new UniqueId((uint)second)], remaining);
        await client.DisconnectAsync(true, ct);
    }

    [Fact]
    public async Task Mailkit_lists_messages_with_envelope_and_body_structure()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = new ImapListenerHarness(structureReader: new Bazaar.Server.Mail.MimeKit.Imap.MimeKitImapStructureReader());
        h.Read.Add(h.AliceId,
            "From: =?utf-8?B?Wm/DqyBNw7xsbGVy?= <zoe@example.test>\r\nTo: Alice <alice@bazaar.test>\r\nSubject: =?utf-8?B?SGVsbG8gV8O2cmxk?=\r\n" +
            "Date: Mon, 30 Nov 2026 12:00:00 +0000\r\nMessage-ID: <e2e@example.test>\r\nMIME-Version: 1.0\r\n" +
            "Content-Type: multipart/mixed; boundary=\"m\"\r\n\r\n--m\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nhello\r\n" +
            "--m\r\nContent-Type: application/pdf; name=report.pdf\r\nContent-Disposition: attachment; filename=report.pdf\r\n" +
            "Content-Transfer-Encoding: base64\r\n\r\nJVBERi0xLjQK\r\n--m--\r\n");
        var secret = await h.SecretAsync("alice");

        using var client = await ConnectAsync(h, secret);
        var inbox = client.Inbox;
        await inbox.OpenAsync(FolderAccess.ReadOnly, ct);

        var summaries = await inbox.FetchAsync(0, -1, MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.BodyStructure, ct);

        var summary = Assert.Single(summaries);
        Assert.Equal("Hello W\u00f6rld", summary.Envelope!.Subject);
        Assert.Equal("Zo\u00eb M\u00fcller", summary.Envelope!.From.Mailboxes.Single().Name);
        Assert.Equal("zoe@example.test", summary.Envelope!.From.Mailboxes.Single().Address);
        Assert.Equal("alice@bazaar.test", summary.Envelope!.To.Mailboxes.Single().Address);
        Assert.Equal("e2e@example.test", summary.Envelope!.MessageId);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero), summary.Envelope!.Date);
        var attachment = Assert.Single(summary.Attachments);
        Assert.Equal("report.pdf", attachment.FileName);
        Assert.Equal("application/pdf", attachment.ContentType.MimeType, ignoreCase: true);
        Assert.NotNull(summary.TextBody);
        await client.DisconnectAsync(true, ct);
    }

    [Fact]
    public async Task Mailkit_login_with_a_wrong_password_fails()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = new ImapListenerHarness();
        using var client = new ImapClient();
#pragma warning disable CA5359 // Loopback test with a throwaway self-signed certificate.
        client.ServerCertificateValidationCallback = (_, _, _, _) => true;
#pragma warning restore CA5359
        await client.ConnectAsync("localhost", h.Port, SecureSocketOptions.SslOnConnect, ct);

        await Assert.ThrowsAsync<AuthenticationException>(() => client.AuthenticateAsync("alice@bazaar.test", "wrong", ct));
    }

    [Fact]
    public async Task A_plaintext_connection_never_gets_an_imap_byte_and_cannot_log_in()
    {
        await using var h = new ImapListenerHarness();
        var secret = await h.SecretAsync("alice");
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, h.Port, TestContext.Current.CancellationToken);
        var stream = tcp.GetStream();

        await stream.WriteAsync(Encoding.ASCII.GetBytes($"a LOGIN alice@bazaar.test {secret}\r\n"), TestContext.Current.CancellationToken);
        var received = new List<byte>();
        var buffer = new byte[1024];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer, cts.Token)) > 0)
            {
                received.AddRange(buffer.AsSpan(0, read).ToArray());
            }
        }
        catch (IOException)
        {
            // Reset by the server: closed.
        }

        var text = Encoding.Latin1.GetString([.. received]);
        Assert.DoesNotContain("IMAP4rev1", text, StringComparison.Ordinal);
        Assert.DoesNotContain("OK", text, StringComparison.Ordinal);
        Assert.DoesNotContain("LOGIN", text, StringComparison.Ordinal);
        Assert.Empty(h.Authenticator.Remotes);
    }

    [Fact]
    public async Task Over_tls_the_greeting_comes_first_and_five_failed_logins_close_the_connection()
    {
        await using var h = new ImapListenerHarness();
        var (client, ssl, tcp) = await h.ConnectTlsAsync();
        using var _ = tcp;
        await using var __ = ssl;

        Assert.StartsWith("* OK [CAPABILITY IMAP4rev1", await client.ReadLineAsync() ?? string.Empty, StringComparison.Ordinal);
        List<string> last = [];
        for (var i = 0; i < 5; i++)
        {
            last = await client.CommandAsync("t" + i, "LOGIN alice@bazaar.test wrong");
        }

        Assert.Contains("* BYE Too many failed logins", last);
        Assert.True(await client.IsClosedAsync());
        Assert.Equal(5, h.Authenticator.Remotes.Count);
    }

    [Fact]
    public async Task The_failure_window_per_address_is_shared_across_connections()
    {
        await using var h = new ImapListenerHarness(() => ImapListenerOptions.Create(IPAddress.Loopback, 0, authFailuresPerIpPerHour: 3));
        var secret = await h.SecretAsync("alice");
        for (var round = 0; round < 3; round++)
        {
            var (c, s, t) = await h.ConnectTlsAsync();
            using var _ = t;
            await using var __ = s;
            await c.ReadLineAsync();
            await c.CommandAsync("a", "LOGIN alice@bazaar.test wrong");
        }

        var (client, ssl, tcp) = await h.ConnectTlsAsync();
        using var ___ = tcp;
        await using var ____ = ssl;
        await client.ReadLineAsync();
        var blocked = await client.CommandAsync("b", $"LOGIN alice@bazaar.test {secret}");

        Assert.StartsWith("b NO [AUTHENTICATIONFAILED]", blocked[^1], StringComparison.Ordinal);
        Assert.Equal(3, h.Authenticator.Remotes.Count);
    }

    [Fact]
    public async Task The_per_address_connection_cap_closes_extra_connections_without_a_plaintext_reply()
    {
        await using var h = new ImapListenerHarness(() => ImapListenerOptions.Create(IPAddress.Loopback, 0, connectionsPerIp: 2));
        var held = new List<(ImapTestClient Client, System.Net.Security.SslStream Ssl, TcpClient Tcp)>();
        try
        {
            held.Add(await h.ConnectTlsAsync());
            held.Add(await h.ConnectTlsAsync());
            await Task.Delay(100, TestContext.Current.CancellationToken);

            using var extra = new TcpClient();
            await extra.ConnectAsync(IPAddress.Loopback, h.Port, TestContext.Current.CancellationToken);
            var stream = extra.GetStream();
            var buffer = new byte[256];
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            int read;
            try
            {
                read = await stream.ReadAsync(buffer, cts.Token);
            }
            catch (IOException)
            {
                read = 0;
            }

            Assert.Equal(0, read);
            Assert.Equal(2, h.Gate.Open);
        }
        finally
        {
            foreach (var (_, ssl, tcp) in held)
            {
                await ssl.DisposeAsync();
                tcp.Dispose();
            }
        }
    }

    [Fact]
    public async Task A_closed_connection_frees_its_slot()
    {
        await using var h = new ImapListenerHarness();
        var (client, ssl, tcp) = await h.ConnectTlsAsync();
        await client.ReadLineAsync();
        Assert.Equal(1, h.Gate.Open);

        await ssl.DisposeAsync();
        tcp.Dispose();
        for (var i = 0; i < 100 && h.Gate.Open > 0; i++)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.Equal(0, h.Gate.Open);
    }

    [Fact]
    public async Task A_garbage_handshake_is_dropped_and_the_listener_keeps_serving()
    {
        await using var h = new ImapListenerHarness();
        using (var junk = new TcpClient())
        {
            await junk.ConnectAsync(IPAddress.Loopback, h.Port, TestContext.Current.CancellationToken);
            await junk.GetStream().WriteAsync(new byte[2000].Select(_ => (byte)0x41).ToArray(), TestContext.Current.CancellationToken);
        }

        var secret = await h.SecretAsync("alice");
        using var client = await ConnectAsync(h, secret);

        Assert.True(client.IsAuthenticated);
    }

    [Fact]
    public async Task A_mailbox_over_mailkit_cannot_open_anothers_folder_by_name()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = new ImapListenerHarness();
        h.Read.Add(h.Store.IdOf(SessionHarness.Domain, "bob"), "From: x@y.test\r\nSubject: BOBS PRIVATE\r\n\r\nbob\r\n");
        var secret = await h.SecretAsync("alice");
        using var client = await ConnectAsync(h, secret);

        await Assert.ThrowsAnyAsync<Exception>(async () => await (await client.GetFolderAsync("bob@bazaar.test", ct)).OpenAsync(FolderAccess.ReadOnly, ct));
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, ct);

        Assert.Equal(0, client.Inbox.Count);
    }

    [Fact]
    public async Task Mailkit_idle_sees_new_mail()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = new ImapListenerHarness(() => ImapListenerOptions.Create(IPAddress.Loopback, 0, idlePoll: TimeSpan.FromMilliseconds(100)));
        var secret = await h.SecretAsync("alice");
        using var client = await ConnectAsync(h, secret);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, ct);
        var arrived = new TaskCompletionSource();
        client.Inbox.CountChanged += (_, _) => arrived.TrySetResult();

        using var done = new CancellationTokenSource();
        var idle = client.IdleAsync(done.Token, ct);
        h.Read.Add(h.AliceId, ImapSessionTests.Mail1);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        await done.CancelAsync();
        await idle;

        Assert.Equal(1, client.Inbox.Count);
    }
}
