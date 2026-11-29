using Bazaar.Server.Mail;
using Bazaar.Server.Notifications;
using Cdax.Notifications;

namespace Bazaar.Server.Notifications.Tests;

public sealed class FakeMailBackend : IMailBackend
{
    public List<OutboundMail> Sent { get; } = [];

    public Task<IReadOnlyList<RawMail>> ReceiveAsync(MailboxRef box, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RawMail>>([]);

    public Task<SendReceipt> SendAsync(OutboundMail mail, CancellationToken ct)
    {
        Sent.Add(mail);
        return Task.FromResult(new SendReceipt(mail.Key, $"msg-{Sent.Count}", AlreadySent: false));
    }

    public Task<BackendHealth> ProbeAsync(CancellationToken ct) =>
        Task.FromResult(new BackendHealth(true, null));
}

public sealed class MailNotificationChannelTests
{
    private static readonly MailboxRef _agent = new("example.test", "agent-one");

    private static NotificationRequest Notice(string key, bool external = false) =>
        new(key, new ChannelId("mail"), "owner@example.test", "Build is green.", external);

    [Fact]
    public async Task SendMapsTheNoticeOntoOneOutboundMailFromTheAgentMailbox()
    {
        var backend = new FakeMailBackend();
        var channel = new MailNotificationChannel(new ChannelId("mail"), _agent, "Status", backend);

        var receipt = await channel.SendAsync(Notice("n1"), CancellationToken.None);

        var mail = backend.Sent.Single();
        Assert.Equal("n1", mail.Key);
        Assert.Equal("agent-one@example.test", mail.From.Address);
        Assert.Equal(["owner@example.test"], mail.To);
        Assert.Equal("Status", mail.Subject);
        Assert.Equal("Build is green.", mail.TextBody);
        Assert.Equal("n1", receipt.Key);
        Assert.Equal("msg-1", receipt.ChannelMessageId);
    }

    [Fact]
    public async Task AnExternallySourcedNoticeIsRefusedAndNothingIsSent()
    {
        var backend = new FakeMailBackend();
        var channel = new MailNotificationChannel(new ChannelId("mail"), _agent, "Status", backend);

        var thrown = await Assert.ThrowsAsync<DeliveryFailedException>(
            () => channel.SendAsync(Notice("n2", external: true), CancellationToken.None));

        Assert.False(thrown.Failure.Retryable);
        Assert.Empty(backend.Sent);
    }

    [Fact]
    public async Task ThroughTheRegistryARepeatedKeyReachesTheBackendOnce()
    {
        var backend = new FakeMailBackend();
        var registry = new NotificationChannelRegistry();
        registry.Register(new MailNotificationChannel(new ChannelId("mail"), _agent, "Status", backend));

        var first = await registry.SendAsync(Notice("same"), CancellationToken.None);
        var second = await registry.SendAsync(Notice("same"), CancellationToken.None);

        Assert.False(first.AlreadySent);
        Assert.True(second.AlreadySent);
        Assert.Single(backend.Sent);
    }

    [Fact]
    public void ABlankSubjectIsRefused()
    {
        Assert.Throws<ArgumentException>(
            () => new MailNotificationChannel(new ChannelId("mail"), _agent, " ", new FakeMailBackend()));
    }
}
