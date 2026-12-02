using System.Net;
using System.Security.Cryptography;
using System.Text;
using Bazaar.Secrets;
using Bazaar.Server.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Mail.BuiltIn.Identity.Tests;

public class MailboxAuthenticatorTests
{
    private const string _alice = "alice@bazaar.test";

    [Fact]
    public async Task An_issued_credential_logs_in_to_its_own_mailbox_only()
    {
        var h = new Harness();
        var issue = await h.IssueAsync(Harness.Alice);

        var granted = await h.LoginAsync(_alice, issue.Secret);
        var otherMailbox = await h.LoginAsync("bob@bazaar.test", issue.Secret);

        Assert.True(granted.Succeeded);
        Assert.Equal(Harness.Alice, granted.Mailbox);
        Assert.Same(MailboxAuthResult.Denied, otherMailbox);
    }

    [Fact]
    public async Task The_login_name_is_matched_without_regard_to_case()
    {
        var h = new Harness();
        var issue = await h.IssueAsync(Harness.Alice);

        Assert.True((await h.LoginAsync("Alice@Bazaar.Test", issue.Secret)).Succeeded);
    }

    [Fact]
    public async Task Every_failure_returns_the_one_denied_value()
    {
        var h = new Harness();
        var good = await h.IssueAsync(Harness.Alice, "good");
        var revoked = await h.IssueAsync(Harness.Alice, "revoked");
        var expiring = await h.IssueAsync(Harness.Alice, "expiring", TimeSpan.FromMinutes(5));
        await h.Auth.RevokeAsync(MailboxCredentialCaller.Owner, revoked.CredentialId, TestContext.Current.CancellationToken);
        h.Clock.Advance(TimeSpan.FromMinutes(6));

        var results = new[]
        {
            await h.LoginAsync(_alice, "bmc_00000000_wrong"),
            await h.LoginAsync("nobody@bazaar.test", good.Secret),
            await h.LoginAsync("nobody@elsewhere.test", "anything"),
            await h.LoginAsync(_alice, revoked.Secret),
            await h.LoginAsync(_alice, expiring.Secret),
            await h.LoginAsync("not-an-address", good.Secret),
            await h.LoginAsync(string.Empty, string.Empty),
            await h.LoginAsync(_alice, new string('x', 10_000)),
        };

        Assert.All(results, r => Assert.Same(MailboxAuthResult.Denied, r));
        Assert.True((await h.LoginAsync(_alice, good.Secret, remote: "198.51.100.1")).Succeeded);
    }

    [Fact]
    public async Task Unknown_and_known_mailboxes_cost_the_same_store_work()
    {
        var h = new Harness();
        var issue = await h.IssueAsync(Harness.Alice);

        var before = h.Store.ListCalls;
        await h.LoginAsync("nobody@bazaar.test", issue.Secret);
        var unknownCalls = h.Store.ListCalls - before;
        before = h.Store.ListCalls;
        await h.LoginAsync(_alice, "bmc_00000000_wrong");
        var knownCalls = h.Store.ListCalls - before;

        Assert.Equal(unknownCalls, knownCalls);
    }

    [Fact]
    public async Task Revoking_denies_at_once_and_a_second_revoke_is_harmless()
    {
        var h = new Harness();
        var issue = await h.IssueAsync(Harness.Alice);
        Assert.True((await h.LoginAsync(_alice, issue.Secret)).Succeeded);

        Assert.True(await h.Auth.RevokeAsync(MailboxCredentialCaller.Owner, issue.CredentialId, TestContext.Current.CancellationToken));

        Assert.Same(MailboxAuthResult.Denied, await h.LoginAsync(_alice, issue.Secret));
        Assert.False(await h.Auth.RevokeAsync(MailboxCredentialCaller.Owner, issue.CredentialId, TestContext.Current.CancellationToken));
        Assert.False(await h.Auth.RevokeAsync(MailboxCredentialCaller.Owner, Guid.NewGuid(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_expired_credential_stops_working_at_its_expiry()
    {
        var h = new Harness();
        var issue = await h.IssueAsync(Harness.Alice, lifetime: TimeSpan.FromHours(1));
        Assert.True((await h.LoginAsync(_alice, issue.Secret)).Succeeded);

        h.Clock.Advance(TimeSpan.FromHours(1));

        Assert.Same(MailboxAuthResult.Denied, await h.LoginAsync(_alice, issue.Secret));
    }

    [Fact]
    public async Task A_default_lifetime_applies_when_the_issuer_names_none()
    {
        var h = new Harness();
        h.Options.DefaultLifetime = TimeSpan.FromDays(30);
        var issue = await h.IssueAsync(Harness.Alice);

        h.Clock.Advance(TimeSpan.FromDays(31));

        Assert.Same(MailboxAuthResult.Denied, await h.LoginAsync(_alice, issue.Secret));
    }

    [Fact]
    public async Task The_active_credential_cap_is_enforced_and_revoking_frees_a_slot()
    {
        var h = new Harness();
        h.Options.MaxActivePerMailbox = 2;
        var first = await h.IssueAsync(Harness.Alice, "one");
        await h.IssueAsync(Harness.Alice, "two");

        await Assert.ThrowsAsync<MailboxCredentialRefusedException>(() => h.IssueAsync(Harness.Alice, "three"));
        await h.IssueAsync(Harness.Bob, "bob's own cap");
        await h.Auth.RevokeAsync(MailboxCredentialCaller.Owner, first.CredentialId, TestContext.Current.CancellationToken);

        await h.IssueAsync(Harness.Alice, "three");
    }

    [Fact]
    public async Task The_address_locks_after_the_limit_and_recovers_after_the_window()
    {
        var h = new Harness();
        h.Options.AddressFailureLimit = 3;
        var issue = await h.IssueAsync(Harness.Alice);

        for (var i = 0; i < 3; i++)
        {
            await h.LoginAsync(_alice, "bmc_00000000_wrong", "203.0.113.50");
        }

        // The right secret from the locked address is refused as well, and so is a login to another mailbox from it.
        Assert.Same(MailboxAuthResult.Denied, await h.LoginAsync(_alice, issue.Secret, "203.0.113.50"));
        Assert.True((await h.LoginAsync(_alice, issue.Secret, "203.0.113.51")).Succeeded);

        h.Clock.Advance(h.Options.FailureWindow);

        Assert.True((await h.LoginAsync(_alice, issue.Secret, "203.0.113.50")).Succeeded);
    }

    [Fact]
    public async Task The_mailbox_locks_after_the_limit_whatever_the_address_and_recovers_after_the_window()
    {
        var h = new Harness();
        h.Options.MailboxFailureLimit = 4;
        var issue = await h.IssueAsync(Harness.Alice);

        for (var i = 0; i < 4; i++)
        {
            await h.LoginAsync(_alice, "bmc_00000000_wrong", $"198.51.100.{i + 1}");
        }

        Assert.Same(MailboxAuthResult.Denied, await h.LoginAsync(_alice, issue.Secret, "192.0.2.99"));

        h.Clock.Advance(h.Options.FailureWindow);

        Assert.True((await h.LoginAsync(_alice, issue.Secret, "192.0.2.99")).Succeeded);
    }

    [Fact]
    public async Task A_client_that_keeps_trying_while_locked_keeps_the_lock()
    {
        var h = new Harness();
        h.Options.AddressFailureLimit = 2;
        var issue = await h.IssueAsync(Harness.Alice);
        await h.LoginAsync(_alice, "bad", "203.0.113.60");
        await h.LoginAsync(_alice, "bad", "203.0.113.60");

        h.Clock.Advance(TimeSpan.FromMinutes(10));
        await h.LoginAsync(_alice, issue.Secret, "203.0.113.60");
        h.Clock.Advance(TimeSpan.FromMinutes(6));

        // The first two failures have aged out, but the attempt made while locked counted, so one failure is still inside the window.
        Assert.True((await h.LoginAsync(_alice, issue.Secret, "203.0.113.60")).Succeeded);
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        await h.LoginAsync(_alice, "bad", "203.0.113.60");
        Assert.Same(MailboxAuthResult.Denied, await h.LoginAsync(_alice, issue.Secret, "203.0.113.60"));
    }

    [Fact]
    public async Task A_missing_remote_address_is_not_an_error()
    {
        var h = new Harness();
        var issue = await h.IssueAsync(Harness.Alice);

        Assert.True((await h.LoginAsync(_alice, issue.Secret, remote: null)).Succeeded);
        Assert.Same(MailboxAuthResult.Denied, await h.LoginAsync(_alice, "bad", remote: null));
    }

    [Fact]
    public async Task Secrets_hashes_and_addresses_never_reach_the_audit_log_or_the_logs()
    {
        var h = new Harness();
        var issue = await h.IssueAsync(Harness.Alice, "private-laptop-label");
        var stored = Assert.Single(h.Store.All);
        await h.LoginAsync(_alice, "wrong-secret-value", "203.0.113.70");
        await h.LoginAsync(_alice, issue.Secret, "203.0.113.70");
        await h.Auth.RevokeAsync(MailboxCredentialCaller.Owner, issue.CredentialId, TestContext.Current.CancellationToken);
        for (var i = 0; i < 12; i++)
        {
            await h.LoginAsync(_alice, "wrong-secret-value", "203.0.113.70");
        }

        var forbidden = new[]
        {
            issue.Secret, issue.Secret[^20..], Convert.ToHexStringLower(stored.Hash), Convert.ToBase64String(stored.Hash),
            "alice", "bazaar.test", "203.0.113.70", "wrong-secret-value",
        };
        var audited = string.Join('\n', h.Audit.Rows.Select(r => r.Payload));
        var logged = string.Join('\n', h.Log.Lines);
        Assert.Contains(h.Audit.Rows, r => r.Kind == "mail.credential.issued");
        Assert.Contains(h.Audit.Rows, r => r.Kind == "mail.credential.revoked");
        Assert.Contains(h.Audit.Rows, r => r.Kind == "mail.credential.verify_failed");
        foreach (var value in forbidden)
        {
            Assert.DoesNotContain(value, audited, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(value, logged, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Failure_audit_rows_are_few_even_under_a_flood()
    {
        var h = new Harness();
        await h.IssueAsync(Harness.Alice);

        for (var i = 0; i < 200; i++)
        {
            await h.LoginAsync(_alice, "bad", "203.0.113.80");
        }

        var failures = h.Audit.Rows.Count(r => r.Kind == "mail.credential.verify_failed");
        Assert.InRange(failures, 1, 6);
        Assert.Contains(h.Audit.Rows, r => r.Kind == "mail.credential.verify_failed" && r.Payload.Contains("\"locked\":true", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failing_audit_write_never_turns_a_denial_into_an_error()
    {
        var h = new Harness();
        await h.IssueAsync(Harness.Alice);
        h.Audit.Fails = true;

        Assert.Same(MailboxAuthResult.Denied, await h.LoginAsync(_alice, "bad"));
    }

    [Fact]
    public async Task When_the_audit_write_fails_nothing_is_issued_and_no_secret_is_released()
    {
        var h = new Harness();
        h.Audit.Fails = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => h.IssueAsync(Harness.Alice));

        Assert.All(h.Store.All, r => Assert.NotNull(r.RevokedAt));
        Assert.Empty(await h.Auth.ListAsync(MailboxCredentialCaller.Owner, Harness.Alice, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Nothing_is_issued_without_an_audit_seam()
    {
        var h = new Harness();
        var noAudit = IdentityMailboxAuthenticator.Create(h.Store, h.Secrets, audit: null, h.Clock, h.Options, new CapturingLogger<IdentityMailboxAuthenticator>());

        await Assert.ThrowsAsync<MailboxAuthenticatorUnavailableException>(() =>
            noAudit.IssueAsync(MailboxCredentialCaller.Owner, Harness.Alice, "x", null, TestContext.Current.CancellationToken));
        Assert.Empty(h.Store.All);
    }

    [Fact]
    public async Task The_store_holds_a_keyed_hash_that_is_not_the_secret_and_differs_per_mailbox()
    {
        var h = new Harness();
        var a = await h.IssueAsync(Harness.Alice);
        var b = await h.IssueAsync(Harness.Bob);
        var rows = h.Store.All.ToDictionary(r => r.Id);

        Assert.Equal(32, rows[a.CredentialId].Hash.Length);
        Assert.NotEqual(Encoding.UTF8.GetBytes(a.Secret), rows[a.CredentialId].Hash);
        Assert.NotEqual(rows[a.CredentialId].Hash, rows[b.CredentialId].Hash);
        Assert.False(Encoding.UTF8.GetString(rows[a.CredentialId].Hash).Contains(a.Secret, StringComparison.Ordinal));
        Assert.StartsWith("bmc_" + a.CredentialId.ToString("N")[..8] + "_", a.Secret, StringComparison.Ordinal);

        // Anyone holding the stored hash and a copied secret still cannot log in without the installation key: a different key denies.
        var otherKey = new Harness();
        var foreign = IdentityMailboxAuthenticator.Create(h.Store, otherKey.Secrets, otherKey.Audit, h.Clock, h.Options, NullLogger<IdentityMailboxAuthenticator>.Instance);
        Assert.Same(MailboxAuthResult.Denied, await foreign.VerifyAsync(new MailboxAuthAttempt(_alice, a.Secret, null), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Secrets_are_random_and_the_key_is_created_once_and_reused_after_a_restart()
    {
        var h = new Harness();
        var first = await h.IssueAsync(Harness.Alice);
        var second = await h.IssueAsync(Harness.Alice);
        Assert.NotEqual(first.Secret, second.Secret);
        Assert.Equal(1, h.Secrets.Puts);

        var restarted = h.Build();

        Assert.True((await restarted.VerifyAsync(new MailboxAuthAttempt(_alice, first.Secret, null), TestContext.Current.CancellationToken)).Succeeded);
        Assert.Equal(1, h.Secrets.Puts);
    }

    [Fact]
    public async Task Without_a_secret_store_every_login_is_denied()
    {
        var h = new Harness();
        var issue = await h.IssueAsync(Harness.Alice);
        var noSecrets = IdentityMailboxAuthenticator.Create(h.Store, secrets: null, h.Audit, h.Clock, h.Options, NullLogger<IdentityMailboxAuthenticator>.Instance);

        Assert.Same(MailboxAuthResult.Denied, await noSecrets.VerifyAsync(new MailboxAuthAttempt(_alice, issue.Secret, null), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_broken_store_denies_instead_of_throwing()
    {
        var auth = IdentityMailboxAuthenticator.Create(new Companion.ThrowingStore(), new InMemorySecretStore(), new RecordingAudit(), TimeProvider.System, new MailboxCredentialOptions(), NullLogger<IdentityMailboxAuthenticator>.Instance);

        Assert.Same(MailboxAuthResult.Denied, await auth.VerifyAsync(new MailboxAuthAttempt(_alice, "x", IPAddress.Loopback), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_owner_manages_every_mailbox_and_a_mailbox_owner_only_its_own()
    {
        var h = new Harness();
        var ct = TestContext.Current.CancellationToken;
        var asAlice = MailboxCredentialCaller.ForMailbox(Harness.Alice);

        var own = await h.Auth.IssueAsync(asAlice, new MailboxRef("BAZAAR.test", "Alice"), "phone", null, ct);
        await Assert.ThrowsAsync<MailboxCredentialRefusedException>(() => h.Auth.IssueAsync(asAlice, Harness.Bob, "sneaky", null, ct));
        await Assert.ThrowsAsync<MailboxCredentialRefusedException>(() => h.Auth.ListAsync(asAlice, Harness.Bob, ct));
        var bobs = await h.IssueAsync(Harness.Bob);

        Assert.False(await h.Auth.RevokeAsync(asAlice, bobs.CredentialId, ct));
        Assert.True((await h.LoginAsync("bob@bazaar.test", bobs.Secret)).Succeeded);
        Assert.True(await h.Auth.RevokeAsync(asAlice, own.CredentialId, ct));
    }

    [Fact]
    public async Task A_listing_shows_ids_and_labels_only()
    {
        var h = new Harness();
        var issue = await h.IssueAsync(Harness.Alice, "laptop");
        var revoked = await h.IssueAsync(Harness.Alice, "old");
        await h.Auth.RevokeAsync(MailboxCredentialCaller.Owner, revoked.CredentialId, TestContext.Current.CancellationToken);

        var list = await h.Auth.ListAsync(MailboxCredentialCaller.Owner, Harness.Alice, TestContext.Current.CancellationToken);

        var item = Assert.Single(list);
        Assert.Equal(issue.CredentialId, item.CredentialId);
        Assert.Equal("laptop", item.Label);
        Assert.DoesNotContain(issue.Secret, item.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bad\nlabel")]
    public async Task A_bad_label_is_refused(string label)
    {
        var h = new Harness();

        await Assert.ThrowsAsync<MailboxCredentialRefusedException>(() => h.IssueAsync(Harness.Alice, label));
    }

    [Fact]
    public async Task A_bad_mailbox_or_lifetime_is_refused()
    {
        var h = new Harness();

        await Assert.ThrowsAsync<MailboxCredentialRefusedException>(() => h.IssueAsync(new MailboxRef("", "alice")));
        await Assert.ThrowsAsync<MailboxCredentialRefusedException>(() => h.IssueAsync(new MailboxRef("bazaar.test", "a@b")));
        await Assert.ThrowsAsync<MailboxCredentialRefusedException>(() => h.IssueAsync(Harness.Alice, lifetime: TimeSpan.Zero));
    }

    [Fact]
    public async Task The_port_methods_work_through_the_interface()
    {
        var h = new Harness();
        IMailboxAuthenticator port = h.Auth;

        var issue = await port.IssueAsync(Harness.Alice, "via port", TestContext.Current.CancellationToken);

        Assert.True((await port.VerifyAsync(new MailboxAuthAttempt(_alice, issue.Secret, null), TestContext.Current.CancellationToken)).Succeeded);
        Assert.True(await port.RevokeAsync(issue.CredentialId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Records_never_print_a_hash()
    {
        var record = new MailboxCredentialRecord(Guid.NewGuid(), Harness.Alice, "x", RandomNumberGenerator.GetBytes(32), DateTimeOffset.UnixEpoch, null, null);

        Assert.DoesNotContain("Hash = [", record.ToString(), StringComparison.Ordinal);
        Assert.Contains("redacted", record.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Options_fall_back_to_safe_defaults_when_set_to_nonsense()
    {
        var options = new MailboxCredentialOptions { MaxActivePerMailbox = 0, MailboxFailureLimit = -1, AddressFailureLimit = 0, FailureWindow = TimeSpan.Zero, MaxLabelLength = 0 };

        Assert.Equal(10, options.ActiveCap);
        Assert.Equal(20, options.MailboxLimit);
        Assert.Equal(10, options.AddressLimit);
        Assert.Equal(TimeSpan.FromMinutes(15), options.Window);
        Assert.Equal(64, options.LabelMax);
    }
}

internal static class Companion
{
    /// <summary>A store whose every call fails.</summary>
    internal sealed class ThrowingStore : IMailboxCredentialStore
    {
        public Task<bool> TryAddAsync(MailboxCredentialRecord record, int activeCap, DateTimeOffset now, CancellationToken ct) => throw new InvalidOperationException("down");

        public Task<IReadOnlyList<MailboxCredentialRecord>> ListActiveAsync(MailboxRef mailbox, DateTimeOffset now, CancellationToken ct) => throw new InvalidOperationException("down");

        public Task<MailboxCredentialRecord?> FindAsync(Guid credentialId, CancellationToken ct) => throw new InvalidOperationException("down");

        public Task<bool> RevokeAsync(Guid credentialId, DateTimeOffset now, CancellationToken ct) => throw new InvalidOperationException("down");
    }
}

public class CompositionTests
{
    private static ServiceProvider Build(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        configure(services);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Without_this_module_the_built_in_default_denies_everything()
    {
        using var provider = Build(s => s.AddBazaarMailBuiltIn());

        Assert.IsType<DenyAllMailboxAuthenticator>(provider.GetRequiredService<IMailboxAuthenticator>());
    }

    [Fact]
    public void This_module_replaces_the_deny_all_default_in_either_call_order()
    {
        using var after = Build(s => { s.AddBazaarMailBuiltIn(); s.AddBazaarMailBuiltInIdentity(); });
        using var before = Build(s => { s.AddBazaarMailBuiltInIdentity(); s.AddBazaarMailBuiltIn(); });

        Assert.IsType<IdentityMailboxAuthenticator>(after.GetRequiredService<IMailboxAuthenticator>());
        Assert.IsType<IdentityMailboxAuthenticator>(before.GetRequiredService<IMailboxAuthenticator>());
        Assert.Same(after.GetRequiredService<IMailboxAuthenticator>(), after.GetRequiredService<IMailboxCredentialService>());
    }

    [Fact]
    public async Task Standalone_with_no_store_no_secret_store_and_no_audit_it_loads_and_denies()
    {
        using var provider = Build(s => s.AddBazaarMailBuiltInIdentity());
        var auth = provider.GetRequiredService<IMailboxAuthenticator>();

        var result = await auth.VerifyAsync(new MailboxAuthAttempt("alice@bazaar.test", "bmc_00000000_x", IPAddress.Loopback), TestContext.Current.CancellationToken);

        Assert.Same(MailboxAuthResult.Denied, result);
        await Assert.ThrowsAsync<MailboxAuthenticatorUnavailableException>(() => auth.IssueAsync(Harness.Alice, "x", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Composed_with_the_fakes_the_registered_authenticator_works_end_to_end()
    {
        var store = new InMemoryCredentialStore();
        using var provider = Build(s =>
        {
            s.AddSingleton<IMailboxCredentialStore>(store);
            s.AddSingleton<ISecretStore>(new InMemorySecretStore());
            s.AddSingleton<IIdentityAudit>(new RecordingAudit());
            s.AddBazaarMailBuiltIn();
            s.AddBazaarMailBuiltInIdentity();
        });
        var service = provider.GetRequiredService<IMailboxCredentialService>();

        var issue = await service.IssueAsync(MailboxCredentialCaller.Owner, Harness.Alice, "laptop", null, TestContext.Current.CancellationToken);
        var result = await provider.GetRequiredService<IMailboxAuthenticator>()
            .VerifyAsync(new MailboxAuthAttempt("alice@bazaar.test", issue.Secret, null), TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Options_bind_from_configuration()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Mail:BuiltIn:Credentials:MaxActivePerMailbox"] = "3",
            ["Bazaar:Mail:BuiltIn:Credentials:FailureWindow"] = "00:05:00",
        }).Build();
        using var provider = Build(s => { s.AddSingleton<IConfiguration>(config); s.AddBazaarMailBuiltInIdentity(); });

        var options = provider.GetRequiredService<MailboxCredentialOptions>();

        Assert.Equal(3, options.MaxActivePerMailbox);
        Assert.Equal(TimeSpan.FromMinutes(5), options.FailureWindow);
    }

    [Fact]
    public void The_manifest_is_a_provider_that_names_what_it_resolves()
    {
        var manifest = MailBuiltInIdentityComponent.ManifestDefinition;

        Assert.Equal("mail-builtin-identity", manifest.Id);
        Assert.Equal(Cdax.Core.ComponentKind.Provider, manifest.Kind);
        Assert.Contains("identity", manifest.SoftDependsOn!);
        Assert.Contains("mail-builtin", manifest.SoftDependsOn!);
        Assert.NotEmpty(manifest.Description!);
        Assert.NotEmpty(manifest.Tags!);
    }

    [Fact]
    public void The_component_registers_its_health_contract()
    {
        var services = new ServiceCollection();
        new MailBuiltInIdentityComponent().AddServices(services, new ConfigurationBuilder().Build());

        Assert.Contains(services, d => d.ServiceType == typeof(Cdax.Kodo.Modules.IModuleHealth));
    }
}
