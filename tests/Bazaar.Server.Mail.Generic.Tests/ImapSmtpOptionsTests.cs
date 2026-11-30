using Bazaar.Server.Mail.Generic;
using MailKit.Security;

namespace Bazaar.Server.Mail.Generic.Tests;

public sealed class ImapSmtpOptionsTests
{
    private static ImapSmtpOptions Tls() => new("imap.example.net", 993, SecureSocketOptions.SslOnConnect,
        "smtp.example.net", 587, SecureSocketOptions.StartTls);

    [Fact]
    public void Tls_transports_validate()
    {
        Tls().Validate();
    }

    [Fact]
    public void Plaintext_transport_is_refused_by_default()
    {
        var plain = Tls() with { SmtpSecurity = SecureSocketOptions.None };
        Assert.Throws<InvalidOperationException>(() => plain.Validate());
    }

    [Fact]
    public void Bad_port_is_refused()
    {
        var bad = Tls() with { ImapPort = 0 };
        Assert.Throws<InvalidOperationException>(() => bad.Validate());
    }

    [Fact]
    public void The_default_operation_timeout_is_one_minute()
    {
        Assert.Equal(TimeSpan.FromSeconds(60), Tls().OperationTimeout);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(601)]
    public void An_operation_timeout_outside_zero_to_ten_minutes_is_refused(int seconds)
    {
        var bad = Tls() with { OperationTimeout = TimeSpan.FromSeconds(seconds) };
        Assert.Throws<InvalidOperationException>(() => bad.Validate());
    }
}
