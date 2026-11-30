using System.Net;
using System.Text;
using Bazaar.Server.Mail.BuiltIn.Tests.Support;

namespace Bazaar.Server.Mail.BuiltIn.Tests;

/// <summary>The hard limits of doc 22: every one is a floor that holds on both listeners.</summary>
public class HardLimitTests
{
    private static BuiltInListenerOptions Tight(MailListenerRole role, int? recipients = null, int? perIp = null, int? global = null, TimeSpan? wait = null) =>
        BuiltInListenerOptions.Create(
            role,
            IPAddress.Loopback,
            0,
            1024 * 1024,
            maxRecipients: recipients ?? BuiltInMailFloors.MaxRecipients,
            connectionsPerIp: perIp ?? BuiltInMailFloors.MaxConnectionsPerIp,
            globalConnections: global ?? BuiltInMailFloors.MaxConnectionsGlobal,
            commandWait: wait);

    [Fact]
    public async Task The_101st_command_on_one_connection_closes_it()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive);
        using var raw = await harness.ConnectRawAsync();
        await raw.ReadAsync();
        var closed = false;

        for (var i = 0; i < 100 && !closed; i++)
        {
            closed = (await raw.SendAsync("NOOP\r\n")).Contains("<closed>", StringComparison.Ordinal);
        }

        // The first 100 commands were answered; the 101st is the one that ends the connection.
        Assert.False(closed);
        await raw.WriteAsync(Encoding.ASCII.GetBytes("NOOP\r\n"));
        Assert.True(await raw.IsClosedAsync());
    }

    [Fact]
    public async Task Garbage_commands_count_toward_the_command_cap()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive);
        using var raw = await harness.ConnectRawAsync();
        await raw.ReadAsync();

        for (var i = 0; i < 130; i++)
        {
            await raw.WriteAsync(Encoding.ASCII.GetBytes("XYZZY nonsense\r\n"));
        }

        Assert.True(await raw.IsClosedAsync());
    }

    [Theory]
    [InlineData(MailListenerRole.Receive)]
    [InlineData(MailListenerRole.Submission)]
    public async Task A_line_over_998_bytes_closes_the_connection_and_a_line_of_exactly_998_does_not(MailListenerRole role)
    {
        await using var harness = await ListenerHarness.StartAsync(role);
        using var ok = await harness.ConnectRawAsync();
        await ok.ReadAsync();
        var exact = "NOOP " + new string('a', 998 - 5) + "\r\n";
        Assert.Equal(998 + 2, exact.Length);
        var reply = await ok.SendAsync(exact);
        Assert.DoesNotContain("<closed>", reply, StringComparison.Ordinal);

        using var tooLong = await harness.ConnectRawAsync();
        await tooLong.ReadAsync();
        await tooLong.WriteAsync(Encoding.ASCII.GetBytes("NOOP " + new string('a', 1000) + "\r\n"));

        Assert.True(await tooLong.IsClosedAsync());
    }

    [Fact]
    public async Task A_line_that_never_ends_is_cut_off_after_the_cap_not_buffered()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive);
        using var raw = await harness.ConnectRawAsync();
        await raw.ReadAsync();

        for (var i = 0; i < 64; i++)
        {
            await raw.WriteAsync(Encoding.ASCII.GetBytes(new string('A', 1024)));
        }

        Assert.True(await raw.IsClosedAsync());
    }

    [Fact]
    public async Task A_long_line_inside_a_message_body_closes_the_connection_too()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive);
        using var raw = await harness.ConnectRawAsync();
        await raw.ReadAsync();
        await raw.SendAsync("EHLO c.example\r\n");
        await raw.SendAsync("MAIL FROM:<a@elsewhere.example>\r\n");
        await raw.SendAsync("RCPT TO:<alice@bazaar.test>\r\n");
        await raw.SendAsync("DATA\r\n");

        await raw.WriteAsync(Encoding.ASCII.GetBytes("Subject: x\r\n\r\n" + new string('b', 5000) + "\r\n.\r\n"));

        Assert.True(await raw.IsClosedAsync());
        Assert.Empty(harness.Sink.Inbound);
    }

    [Fact]
    public async Task More_recipients_than_the_cap_get_452()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive, role => Tight(role, recipients: 3));
        using var raw = await harness.ConnectRawAsync();
        await raw.ReadAsync();
        await raw.SendAsync("EHLO c.example\r\n");
        await raw.SendAsync("MAIL FROM:<a@elsewhere.example>\r\n");

        for (var i = 0; i < 3; i++)
        {
            Assert.StartsWith("250", await raw.SendAsync("RCPT TO:<alice@bazaar.test>\r\n"), StringComparison.Ordinal);
        }

        Assert.StartsWith("452", await raw.SendAsync("RCPT TO:<alice@bazaar.test>\r\n"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_per_address_connection_cap_refuses_the_extra_connection_and_frees_the_slot_on_close()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive, role => Tight(role, perIp: 2));
        var first = await harness.ConnectRawAsync();
        var second = await harness.ConnectRawAsync();
        Assert.StartsWith("220", await first.ReadAsync(), StringComparison.Ordinal);
        Assert.StartsWith("220", await second.ReadAsync(), StringComparison.Ordinal);

        using (var third = await harness.ConnectRawAsync())
        {
            Assert.StartsWith("421", await third.ReadAsync(), StringComparison.Ordinal);
        }

        first.Dispose();
        await WaitForOpenAsync(harness, 1);
        using var again = await harness.ConnectRawAsync();
        Assert.StartsWith("220", await again.ReadAsync(), StringComparison.Ordinal);
        second.Dispose();
    }

    [Fact]
    public async Task The_global_connection_cap_holds_across_connections()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive, role => Tight(role, global: 3));
        var held = new List<RawClient>();
        for (var i = 0; i < 3; i++)
        {
            var client = await harness.ConnectRawAsync();
            Assert.StartsWith("220", await client.ReadAsync(), StringComparison.Ordinal);
            held.Add(client);
        }

        using var extra = await harness.ConnectRawAsync();

        Assert.StartsWith("421", await extra.ReadAsync(), StringComparison.Ordinal);
        Assert.Equal(3, harness.Gate.Open);
        held.ForEach(c => c.Dispose());
    }

    [Fact]
    public async Task A_client_that_goes_quiet_is_dropped_at_the_command_wait()
    {
        await using var harness = await ListenerHarness.StartAsync(MailListenerRole.Receive, role => Tight(role, wait: TimeSpan.FromSeconds(1)));
        using var raw = await harness.ConnectRawAsync();
        await raw.ReadAsync();

        Assert.True(await raw.IsClosedAsync(15000));
        await WaitForOpenAsync(harness, 0);
    }

    [Fact]
    public void Settings_can_only_tighten_the_floors_never_loosen_them()
    {
        var loose = BuiltInListenerOptions.Create(
            MailListenerRole.Receive, IPAddress.Loopback, 25, long.MaxValue,
            maxRecipients: 5000, authFailuresPerIpPerHour: 9999, connectionsPerIp: 9999, globalConnections: 99999,
            maxCommandsPerConnection: 99999, commandWait: TimeSpan.FromHours(1));

        Assert.Equal(25L * 1024 * 1024, loose.MaxMessageBytes);
        Assert.Equal(100, loose.MaxRecipients);
        Assert.Equal(10, loose.AuthFailuresPerIpPerHour);
        Assert.Equal(10, loose.ConnectionsPerIp);
        Assert.Equal(200, loose.GlobalConnections);
        Assert.Equal(100, loose.MaxCommandsPerConnection);
        Assert.Equal(TimeSpan.FromSeconds(60), loose.CommandWait);
        Assert.Equal(998, loose.MaxLineBytes);
        Assert.Equal(5, loose.MaxFailedAuthPerConnection);

        var tight = BuiltInListenerOptions.Create(MailListenerRole.Receive, IPAddress.Loopback, 25, 1000, 3, 2, 1, 7, 9, TimeSpan.FromSeconds(5));
        Assert.Equal(1000, tight.MaxMessageBytes);
        Assert.Equal(3, tight.MaxRecipients);
        Assert.Equal(2, tight.AuthFailuresPerIpPerHour);
        Assert.Equal(1, tight.ConnectionsPerIp);
        Assert.Equal(7, tight.GlobalConnections);
        Assert.Equal(9, tight.MaxCommandsPerConnection);
        Assert.Equal(TimeSpan.FromSeconds(5), tight.CommandWait);
    }

    [Fact]
    public void A_zero_or_negative_message_size_falls_back_to_the_cap_not_to_unlimited()
    {
        Assert.Equal(BuiltInMailFloors.MaxMessageBytesCap, BuiltInListenerOptions.Create(MailListenerRole.Receive, IPAddress.Loopback, 25, 0).MaxMessageBytes);
        Assert.Equal(BuiltInMailFloors.MaxMessageBytesCap, BuiltInListenerOptions.Create(MailListenerRole.Receive, IPAddress.Loopback, 25, -5).MaxMessageBytes);
    }

    internal static async Task WaitForOpenAsync(ListenerHarness harness, int expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (harness.Gate.Open != expected && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        Assert.Equal(expected, harness.Gate.Open);
    }
}
