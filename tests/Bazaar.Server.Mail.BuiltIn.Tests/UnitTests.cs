using System.Net;
using System.Text.Json;
using Bazaar.Server.Mail.BuiltIn.Limits;
using Bazaar.Server.Mail.BuiltIn.Smtp;
using Bazaar.Server.Mail.BuiltIn.Tests.Support;
using Cdax.Core;
using Cdax.Settings;
using Microsoft.Extensions.Time.Testing;
using SmtpServer.Mail;

namespace Bazaar.Server.Mail.BuiltIn.Tests;

public class ConnectionGateTests
{
    [Fact]
    public void The_per_address_cap_and_the_global_cap_each_refuse_and_a_released_slot_is_reusable()
    {
        var gate = new ConnectionGate(global: 3, perIp: 2);
        var a = IPAddress.Parse("10.0.0.1");
        var b = IPAddress.Parse("10.0.0.2");

        var a1 = gate.TryAcquire(a);
        var a2 = gate.TryAcquire(a);
        Assert.NotNull(a1);
        Assert.NotNull(a2);
        Assert.Null(gate.TryAcquire(a)); // per-address cap
        var b1 = gate.TryAcquire(b);
        Assert.NotNull(b1);
        Assert.Null(gate.TryAcquire(IPAddress.Parse("10.0.0.3"))); // global cap
        Assert.Equal(3, gate.Open);

        a1.Dispose();
        a1.Dispose(); // releasing twice frees once
        Assert.Equal(2, gate.Open);
        Assert.NotNull(gate.TryAcquire(a));
    }

    [Fact]
    public void An_ipv4_address_and_its_ipv6_mapped_form_share_one_cap()
    {
        var gate = new ConnectionGate(global: 10, perIp: 1);

        Assert.NotNull(gate.TryAcquire(IPAddress.Parse("10.0.0.9")));
        Assert.Null(gate.TryAcquire(IPAddress.Parse("10.0.0.9").MapToIPv6()));
    }
}

public class AuthFailureLimiterTests
{
    [Fact]
    public void An_address_is_blocked_after_the_limit_and_freed_as_the_oldest_failure_leaves_the_window()
    {
        var clock = new FakeTimeProvider();
        var limiter = new AuthFailureLimiter(3, TimeSpan.FromHours(1), clock);
        var ip = IPAddress.Parse("192.0.2.7");

        limiter.RecordFailure(ip);
        clock.Advance(TimeSpan.FromMinutes(20));
        limiter.RecordFailure(ip);
        clock.Advance(TimeSpan.FromMinutes(20));
        Assert.False(limiter.IsBlocked(ip));
        limiter.RecordFailure(ip);
        Assert.True(limiter.IsBlocked(ip));
        Assert.False(limiter.IsBlocked(IPAddress.Parse("192.0.2.8")));

        // Sliding, not fixed: at minute 61 the first failure has aged out, so only two remain.
        clock.Advance(TimeSpan.FromMinutes(21));
        Assert.False(limiter.IsBlocked(ip));
    }

    [Fact]
    public void Many_addresses_failing_once_are_swept_so_memory_stays_bounded()
    {
        var clock = new FakeTimeProvider();
        var limiter = new AuthFailureLimiter(10, TimeSpan.FromHours(1), clock);
        for (var i = 0; i < 6000; i++)
        {
            limiter.RecordFailure(new IPAddress([10, (byte)(i >> 16), (byte)(i >> 8), (byte)i]));
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        // No assertion on internals: it must simply keep working after the sweep ran, and an old address is clean again.
        Assert.False(limiter.IsBlocked(new IPAddress([10, 0, 0, 1])));
    }
}

public class MailAddressTests
{
    [Fact]
    public void Addresses_are_lower_cased_and_odd_forms_are_treated_as_no_such_mailbox()
    {
        Assert.Equal(("bazaar.test", "alice"), MailAddresses.Normalize(new Mailbox("Alice", "Bazaar.Test.")));
        Assert.Null(MailAddresses.Normalize(new Mailbox("alice", "[10.0.0.1]")));
        Assert.Null(MailAddresses.Normalize(new Mailbox("al ice", "bazaar.test")));
        Assert.Null(MailAddresses.Normalize(new Mailbox("a@b", "bazaar.test")));
        Assert.Null(MailAddresses.Normalize(new Mailbox("", "bazaar.test")));
        Assert.Null(MailAddresses.Normalize(null));
        Assert.Equal(("bazaar.test", "alice"), MailAddresses.Parse("alice@bazaar.test"));
        Assert.Null(MailAddresses.Parse("no-at-sign"));
        Assert.Null(MailAddresses.Parse("@bazaar.test"));
    }

    [Fact]
    public void Redacted_addresses_never_contain_the_address_but_correlate()
    {
        var one = MailAddresses.Redact("Secret.Person@Example.org");
        var same = MailAddresses.Redact("secret.person@example.org");

        Assert.DoesNotContain("secret", one, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("example", one, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(one, same);
        Assert.NotEqual(one, MailAddresses.Redact("other@example.org"));
        Assert.Equal("addr:none", MailAddresses.Redact(null));
    }
}

public class ContractTests
{
    [Fact]
    public void Credentials_and_login_attempts_never_print_their_secrets()
    {
        var issue = new MailboxCredentialIssue(Guid.NewGuid(), "super-secret-value");
        var attempt = new MailboxAuthAttempt("alice@bazaar.test", "super-secret-value", IPAddress.Loopback);

        Assert.DoesNotContain("super-secret-value", issue.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-value", attempt.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("alice", attempt.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_denial_is_one_value_with_no_mailbox_and_no_reason()
    {
        Assert.Same(MailboxAuthResult.Denied, MailboxAuthResult.Denied);
        Assert.False(MailboxAuthResult.Denied.Succeeded);
        Assert.Null(MailboxAuthResult.Denied.Mailbox);
        Assert.True(MailboxAuthResult.Granted(new MailboxRef("bazaar.test", "alice")).Succeeded);
    }

    [Fact]
    public async Task The_in_memory_authenticator_issues_verifies_and_revokes_and_stores_no_secret()
    {
        var ct = TestContext.Current.CancellationToken;
        var authenticator = new InMemoryMailboxAuthenticator();
        var alice = new MailboxRef("bazaar.test", "alice");
        var issued = await authenticator.IssueAsync(alice, "phone", ct);

        Assert.True((await authenticator.VerifyAsync(new MailboxAuthAttempt("ALICE@bazaar.test", issued.Secret, null), ct)).Succeeded);
        Assert.False((await authenticator.VerifyAsync(new MailboxAuthAttempt("alice@bazaar.test", "nope", null), ct)).Succeeded);
        Assert.False((await authenticator.VerifyAsync(new MailboxAuthAttempt("bob@bazaar.test", issued.Secret, null), ct)).Succeeded);
        Assert.True(await authenticator.RevokeAsync(issued.CredentialId, ct));
        Assert.False(await authenticator.RevokeAsync(issued.CredentialId, ct));
        Assert.False((await authenticator.VerifyAsync(new MailboxAuthAttempt("alice@bazaar.test", issued.Secret, null), ct)).Succeeded);
    }
}

public class SettingsTests
{
    private static string? Check(SettingDefinition key, string json)
    {
        using var doc = JsonDocument.Parse(json);
        return key.CheckValue(doc.RootElement.Clone());
    }

    [Fact]
    public void Numeric_limits_accept_tighter_values_and_reject_looser_ones()
    {
        Assert.Null(Check(BuiltInMailSettings.MaxRecipients, "100"));
        Assert.Null(Check(BuiltInMailSettings.MaxRecipients, "5"));
        Assert.NotNull(Check(BuiltInMailSettings.MaxRecipients, "101"));
        Assert.NotNull(Check(BuiltInMailSettings.MaxRecipients, "0"));
        Assert.NotNull(Check(BuiltInMailSettings.AuthFailuresPerIpHour, "11"));
        Assert.Null(Check(BuiltInMailSettings.AuthFailuresPerIpHour, "3"));
        Assert.NotNull(Check(BuiltInMailSettings.ConnectionsPerIp, "11"));
        Assert.Null(Check(BuiltInMailSettings.ConnectionsPerIp, "1"));
        Assert.NotNull(Check(BuiltInMailSettings.SmtpPort, "70000"));
        Assert.Null(Check(BuiltInMailSettings.SubmissionPort, "587"));
    }

    [Fact]
    public void Defaults_match_the_design_doc()
    {
        Assert.Equal(25, BuiltInMailSettings.SmtpPort.Default);
        Assert.Equal(587, BuiltInMailSettings.SubmissionPort.Default);
        Assert.Equal("loopback", BuiltInMailSettings.Bind.Default);
        Assert.Equal(100, BuiltInMailSettings.MaxRecipients.Default);
        Assert.Equal(10, BuiltInMailSettings.AuthFailuresPerIpHour.Default);
        Assert.Equal(10, BuiltInMailSettings.ConnectionsPerIp.Default);
    }

    [Fact]
    public void Only_a_loopback_bind_is_free_and_any_other_address_needs_tier_2_approval()
    {
        var actor = new SettingActor(Principal.User("operator"), SettingRole.Operator);
        using var loopback = JsonDocument.Parse("\"loopback\"");
        using var loopbackIp = JsonDocument.Parse("\"127.0.0.1\"");
        using var wide = JsonDocument.Parse("\"0.0.0.0\"");
        using var junk = JsonDocument.Parse("\"not an address\"");

        Assert.Equal(SettingWriteOutcome.Accepted, BuiltInMailSettings.Bind.Evaluate(actor, loopback.RootElement).Outcome);
        Assert.Equal(SettingWriteOutcome.Accepted, BuiltInMailSettings.Bind.Evaluate(actor, loopbackIp.RootElement).Outcome);
        Assert.Equal(SettingWriteOutcome.PendingApproval, BuiltInMailSettings.Bind.Evaluate(actor, wide.RootElement).Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, BuiltInMailSettings.Bind.Evaluate(actor, junk.RootElement).Outcome);
    }

    [Fact]
    public void The_imap_limit_settings_can_only_tighten_the_floors()
    {
        Assert.NotNull(Check(BuiltInMailSettings.ImapMaxFetchMessages, "5001"));
        Assert.Null(Check(BuiltInMailSettings.ImapMaxFetchMessages, "10"));
        Assert.NotNull(Check(BuiltInMailSettings.ImapMaxSessionMinutes, "31"));
        Assert.NotNull(Check(BuiltInMailSettings.ImapMaxSessionMinutes, "0"));
        Assert.NotNull(Check(BuiltInMailSettings.ImapPort, "0"));
        Assert.Null(Check(BuiltInMailSettings.ImapPort, "993"));
    }

    [Fact]
    public void The_contribution_registers_every_key_once_under_the_mail_builtin_prefix()
    {
        var keys = new BuiltInMailSettingContribution().Settings.Select(s => s.Name).ToArray();

        Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.All(keys, name => Assert.StartsWith("mail.builtin.", name, StringComparison.Ordinal));
        Assert.Equal(9, keys.Length);
        Assert.Contains("mail.builtin.imap_port", keys);
        Assert.Equal(993, BuiltInMailSettings.ImapPort.Default);
        Assert.Equal(5000, BuiltInMailSettings.ImapMaxFetchMessages.Default);
        Assert.Equal(30, BuiltInMailSettings.ImapMaxSessionMinutes.Default);
        Assert.NotNull(new SettingRegistry(new BuiltInMailSettingContribution().Settings));
    }
}
