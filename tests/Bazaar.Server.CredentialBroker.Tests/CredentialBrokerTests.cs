using Bazaar.Server.Identity;

namespace Bazaar.Server.CredentialBroker.Tests;

public sealed class CredentialBrokerTests
{
    private static LeaseRefused Refused(LeaseOutcome o) => Assert.IsType<LeaseRefused>(o);

    [Fact]
    public async Task A_github_lease_is_narrowed_to_one_repository_with_the_default_minutes_and_audited()
    {
        var h = new BrokerHarness();

        var granted = await h.GrantAsync();

        Assert.Equal("repo-one", granted.Lease.Target);
        Assert.Equal(TimeSpan.FromMinutes(5), granted.Lease.ExpiresAt - h.Time.GetUtcNow());
        var call = Assert.Single(h.Tokens.Calls);
        Assert.Equal(["repo-one"], call.Repos);
        Assert.Contains("credential.lease.issued", h.Audit.Kinds);
        Assert.NotNull(granted.Token);
    }

    [Fact]
    public async Task The_lease_and_the_audit_entry_hold_no_secret_value_and_the_text_form_is_redacted()
    {
        var h = new BrokerHarness();

        var granted = await h.GrantAsync();

        Assert.DoesNotContain("ghs_secret_token_value", granted.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("ghs_secret_token_value", granted.Lease.ToString(), StringComparison.Ordinal);
        Assert.All(h.Audit.Entries, e => Assert.DoesNotContain("ghs_secret_token_value", e.Payload, StringComparison.Ordinal));
        Assert.All(h.Leases.Leases, l => Assert.DoesNotContain("ghs_secret_token_value", l.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_cookie_lease_is_a_reference_with_no_token()
    {
        var h = new BrokerHarness();

        var granted = await h.GrantAsync(BrokerHarness.Cookie());

        Assert.Null(granted.Token);
        Assert.Equal(BrokerLeaseKind.InjectedCookie, granted.Lease.Kind);
        Assert.StartsWith("site/", granted.Lease.Target, StringComparison.Ordinal);
        Assert.Empty(h.Tokens.Calls);
    }

    [Fact]
    public async Task A_lease_expires_after_its_lifetime()
    {
        var h = new BrokerHarness();
        var granted = await h.GrantAsync(BrokerHarness.GitHub(ttl: TimeSpan.FromMinutes(2)));

        Assert.True((await h.Broker.CheckAsync(BrokerHarness.Agent, granted.Lease.Id)).IsValid);
        h.Time.Advance(TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1));

        var after = await h.Broker.CheckAsync(BrokerHarness.Agent, granted.Lease.Id);
        Assert.False(after.IsValid);
        Assert.Equal(BrokerRefusal.NotActive, after.Refusal);
    }

    [Fact]
    public async Task More_than_one_repository_is_refused_and_no_token_is_minted()
    {
        var h = new BrokerHarness();

        var refused = Refused(await h.Broker.LeaseAsync(BrokerHarness.GitHub(repos: ["repo-one", "repo-two"])));

        Assert.Equal(BrokerRefusal.MultipleRepositories, refused.Reason);
        Assert.Empty(h.Tokens.Calls);
        Assert.Contains("credential.lease.refused", h.Audit.Kinds);
    }

    [Theory]
    [InlineData("*")]
    [InlineData("repo-*")]
    [InlineData("")]
    [InlineData("owner/repo-one")]
    [InlineData("..")]
    public async Task A_wildcard_empty_or_qualified_repository_is_refused(string repo)
    {
        var h = new BrokerHarness();

        Assert.Equal(BrokerRefusal.RepositoryNotSingle, Refused(await h.Broker.LeaseAsync(BrokerHarness.GitHub(repos: [repo]))).Reason);
        Assert.Equal(BrokerRefusal.RepositoryNotSingle, Refused(await h.Broker.LeaseAsync(BrokerHarness.GitHub(repos: []))).Reason);
        Assert.Empty(h.Tokens.Calls);
    }

    [Fact]
    public async Task A_repository_outside_the_grant_is_refused()
    {
        var h = new BrokerHarness();

        Assert.Equal(BrokerRefusal.ExceedsGrant, Refused(await h.Broker.LeaseAsync(BrokerHarness.GitHub(repos: ["repo-three"]))).Reason);
    }

    [Theory]
    [InlineData("contents", "admin")]
    [InlineData("administration", "read")]
    [InlineData("pull_requests", "write")]
    [InlineData("contents", "everything")]
    public async Task Permissions_beyond_the_grant_are_refused(string permission, string level)
    {
        var h = new BrokerHarness();

        var refused = Refused(await h.Broker.LeaseAsync(BrokerHarness.GitHub(permissions: new() { [permission] = level })));

        Assert.Equal(BrokerRefusal.ExceedsGrant, refused.Reason);
        Assert.Empty(h.Tokens.Calls);
    }

    [Fact]
    public async Task An_empty_permission_set_is_refused_because_it_would_mean_everything()
    {
        var h = new BrokerHarness();

        Assert.Equal(BrokerRefusal.Malformed, Refused(await h.Broker.LeaseAsync(BrokerHarness.GitHub(permissions: []))).Reason);
    }

    [Fact]
    public async Task A_ttl_above_the_ceiling_is_refused_not_clamped()
    {
        var h = new BrokerHarness();

        var refused = Refused(await h.Broker.LeaseAsync(BrokerHarness.GitHub(ttl: TimeSpan.FromMinutes(16))));

        Assert.Equal(BrokerRefusal.TtlAboveCeiling, refused.Reason);
        Assert.Empty(h.Leases.Leases);
        Assert.Empty(h.Tokens.Calls);
    }

    [Fact]
    public async Task A_ttl_at_the_ceiling_is_allowed_and_a_zero_ttl_is_malformed()
    {
        var h = new BrokerHarness();

        Assert.IsType<LeaseGranted>(await h.Broker.LeaseAsync(BrokerHarness.GitHub(ttl: TimeSpan.FromMinutes(15))));
        Assert.Equal(BrokerRefusal.Malformed, Refused(await h.Broker.LeaseAsync(BrokerHarness.GitHub(ttl: TimeSpan.Zero))).Reason);
    }

    [Fact]
    public async Task A_setting_that_tries_to_loosen_past_the_floor_is_clamped_audited_and_enforced()
    {
        var h = new BrokerHarness(new CredentialBrokerOptions { MaxLeaseMinutes = 600, DefaultLeaseMinutes = 500 });

        Assert.Equal(TimeSpan.FromMinutes(CredentialBrokerOptions.ShippedMaxLeaseMinutesCeiling), new CredentialBrokerOptions { MaxLeaseMinutes = 600 }.Limits.MaxLease);
        var refused = Refused(await h.Broker.LeaseAsync(BrokerHarness.GitHub(ttl: TimeSpan.FromMinutes(61))));
        var granted = await h.GrantAsync(BrokerHarness.GitHub(ttl: TimeSpan.FromMinutes(60)));

        Assert.Equal(BrokerRefusal.TtlAboveCeiling, refused.Reason);
        Assert.Equal(TimeSpan.FromMinutes(60), granted.Lease.ExpiresAt - h.Time.GetUtcNow());
        Assert.Contains("credential.broker.setting_clamped", h.Audit.Kinds);
        Assert.Single(h.Audit.Kinds, k => k == "credential.broker.setting_clamped");
    }

    [Fact]
    public void A_setting_may_tighten()
    {
        var limits = new CredentialBrokerOptions { MaxLeaseMinutes = 3, DefaultLeaseMinutes = 2 }.Limits;

        Assert.Equal(TimeSpan.FromMinutes(3), limits.MaxLease);
        Assert.Equal(TimeSpan.FromMinutes(2), limits.DefaultLease);
        Assert.Empty(new CredentialBrokerOptions { MaxLeaseMinutes = 3, DefaultLeaseMinutes = 2 }.Clamps);
    }

    [Theory]
    [InlineData("owner-merge")]
    [InlineData("passport")]
    public async Task An_owner_class_credential_is_never_leased(string service)
    {
        var h = new BrokerHarness();
        var request = new BrokerLeaseRequest(BrokerHarness.Agent, service, "merge", null, BrokerLeaseKind.GitHubRepositoryToken, ["repo-one"], new Dictionary<string, string> { ["contents"] = "write" });

        Assert.Equal(BrokerRefusal.OwnerClassCredential, Refused(await h.Broker.LeaseAsync(request)).Reason);
        Assert.Empty(h.Tokens.Calls);
        Assert.Empty(h.Leases.Leases);
    }

    [Fact]
    public async Task A_lookup_under_another_agent_finds_nothing()
    {
        var h = new BrokerHarness();
        var granted = await h.GrantAsync();

        var cross = await h.Broker.CheckAsync(BrokerHarness.Other, granted.Lease.Id);

        Assert.False(cross.IsValid);
        Assert.True((await h.Broker.CheckAsync(BrokerHarness.Agent, granted.Lease.Id)).IsValid);
    }

    [Fact]
    public async Task Each_agent_gets_its_own_lease_and_credential()
    {
        var h = new BrokerHarness();

        var a = await h.GrantAsync(BrokerHarness.GitHub(BrokerHarness.Agent));
        var b = await h.GrantAsync(BrokerHarness.GitHub(BrokerHarness.Other));

        Assert.NotEqual(a.Lease.Id, b.Lease.Id);
        Assert.NotEqual(a.Lease.CredentialId, b.Lease.CredentialId);
    }

    [Fact]
    public async Task A_revoked_lease_is_refused_at_the_next_broker_call()
    {
        var h = new BrokerHarness();
        var granted = await h.GrantAsync();
        Assert.True((await h.Broker.CheckAsync(BrokerHarness.Agent, granted.Lease.Id)).IsValid);

        await h.Broker.RevokeLeaseAsync(BrokerHarness.Agent, granted.Lease.Id, "owner asked");

        var next = await h.Broker.CheckAsync(BrokerHarness.Agent, granted.Lease.Id);
        Assert.False(next.IsValid);
        Assert.Equal(BrokerRefusal.NotActive, next.Refusal);
        Assert.Contains("credential.lease.revoked", h.Audit.Kinds);
    }

    [Fact]
    public async Task Revoking_a_secret_revokes_its_leases_and_blocks_new_ones()
    {
        var h = new BrokerHarness();
        var granted = await h.GrantAsync();

        await h.Broker.RevokeSecretAsync(h.GitHubCredential, "key leaked");

        Assert.False((await h.Broker.CheckAsync(BrokerHarness.Agent, granted.Lease.Id)).IsValid);
        Assert.Equal(BrokerRefusal.NotActive, Refused(await h.Broker.LeaseAsync(BrokerHarness.GitHub())).Reason);
        Assert.Contains("credential.lease.revoked", h.Audit.Kinds);
    }

    [Fact]
    public async Task Revoking_an_agent_revokes_all_its_leases_and_leaves_other_agents()
    {
        var h = new BrokerHarness();
        var a1 = await h.GrantAsync();
        var a2 = await h.GrantAsync(BrokerHarness.Cookie());
        var b = await h.GrantAsync(BrokerHarness.GitHub(BrokerHarness.Other));

        await h.Broker.RevokeAgentAsync(BrokerHarness.Agent, "retired");

        Assert.False((await h.Broker.CheckAsync(BrokerHarness.Agent, a1.Lease.Id)).IsValid);
        Assert.False((await h.Broker.CheckAsync(BrokerHarness.Agent, a2.Lease.Id)).IsValid);
        Assert.True((await h.Broker.CheckAsync(BrokerHarness.Other, b.Lease.Id)).IsValid);
    }

    [Fact]
    public async Task A_global_revoke_ends_every_lease()
    {
        var h = new BrokerHarness();
        var a = await h.GrantAsync();
        var b = await h.GrantAsync(BrokerHarness.GitHub(BrokerHarness.Other));

        await h.Broker.RevokeAllAsync("incident");

        Assert.False((await h.Broker.CheckAsync(BrokerHarness.Agent, a.Lease.Id)).IsValid);
        Assert.False((await h.Broker.CheckAsync(BrokerHarness.Other, b.Lease.Id)).IsValid);
    }

    [Fact]
    public async Task The_kill_switch_revokes_all_of_an_agents_leases_in_one_step_at_the_next_call()
    {
        var h = new BrokerHarness();
        var a1 = await h.GrantAsync();
        var a2 = await h.GrantAsync(BrokerHarness.Cookie());
        var b = await h.GrantAsync(BrokerHarness.GitHub(BrokerHarness.Other));

        h.Kill.Frozen.Add(BrokerHarness.Agent);
        var check = await h.Broker.CheckAsync(BrokerHarness.Agent, a1.Lease.Id);

        Assert.Equal(BrokerRefusal.KillSwitch, check.Refusal);
        Assert.DoesNotContain(h.Leases.Leases, l => l.AgentId == BrokerHarness.Agent && l.RevokedAt is null);
        Assert.Equal(BrokerRefusal.KillSwitch, Refused(await h.Broker.LeaseAsync(BrokerHarness.GitHub())).Reason);
        Assert.True((await h.Broker.CheckAsync(BrokerHarness.Other, b.Lease.Id)).IsValid);
        Assert.Contains("credential.lease.revoked", h.Audit.Kinds);
        Assert.NotNull(a2);
    }

    [Fact]
    public async Task A_global_kill_switch_refuses_every_agent()
    {
        var h = new BrokerHarness();
        var b = await h.GrantAsync(BrokerHarness.GitHub(BrokerHarness.Other));

        h.Kill.Global = true;

        Assert.Equal(BrokerRefusal.KillSwitch, (await h.Broker.CheckAsync(BrokerHarness.Other, b.Lease.Id)).Refusal);
        Assert.Equal(BrokerRefusal.KillSwitch, Refused(await h.Broker.LeaseAsync(BrokerHarness.GitHub(BrokerHarness.Other))).Reason);
    }

    [Fact]
    public async Task A_quarantined_or_hard_tainted_agent_is_refused()
    {
        var h = new BrokerHarness();

        h.State.Quarantined.Add(BrokerHarness.Agent);
        h.State.HardTainted.Add(BrokerHarness.Other);

        Assert.Equal(BrokerRefusal.AgentRestricted, Refused(await h.Broker.LeaseAsync(BrokerHarness.GitHub())).Reason);
        Assert.Equal(BrokerRefusal.AgentRestricted, Refused(await h.Broker.LeaseAsync(BrokerHarness.GitHub(BrokerHarness.Other))).Reason);
    }

    [Fact]
    public async Task With_no_grant_or_no_account_nothing_is_leased()
    {
        var h = new BrokerHarness();
        var noGrant = new BrokerLeaseRequest(BrokerHarness.Agent, "gitlab", "x", null, BrokerLeaseKind.GitHubRepositoryToken, ["repo-one"], new Dictionary<string, string> { ["contents"] = "read" });
        h.Grants.Grants[(BrokerHarness.Agent, "unknown")] = new AgentGrant(CredentialKind.AppKey, 1, ["repo-one"], new Dictionary<string, string> { ["contents"] = "read" });
        var noAccount = noGrant with { Service = "unknown" };

        Assert.Equal(BrokerRefusal.NoGrant, Refused(await h.Broker.LeaseAsync(noGrant)).Reason);
        Assert.Equal(BrokerRefusal.NoAccount, Refused(await h.Broker.LeaseAsync(noAccount)).Reason);
    }

    [Fact]
    public async Task A_failed_audit_write_leases_nothing_and_a_failed_mint_is_refused()
    {
        var h = new BrokerHarness();
        h.Audit.Fail = true;
        Assert.Equal(BrokerRefusal.AuditFailed, Refused(await h.Broker.LeaseAsync(BrokerHarness.GitHub())).Reason);
        Assert.Empty(h.Leases.Leases);

        h.Audit.Fail = false;
        h.Tokens.Fail = true;
        Assert.Equal(BrokerRefusal.MintFailed, Refused(await h.Broker.LeaseAsync(BrokerHarness.GitHub())).Reason);
        Assert.Empty(h.Leases.Leases);
    }

    [Fact]
    public async Task A_revocation_store_that_cannot_answer_fails_closed()
    {
        var h = new BrokerHarness();
        var granted = await h.GrantAsync();
        var down = new Bazaar.Degradation.DegradedPart("credential-broker", "revocation-store", ["db"]);
        var broken = new CredentialBroker(new CredentialBrokerOptions(), h.Leases, h.Directory, h.Grants, h.Tokens, h.Kill, new UnavailableBrokerRevocationStore(down), h.State, new BrokerAuditor(h.Audit, h.Time), h.Time, []);

        Assert.Equal(BrokerRefusal.Unavailable, (await broken.CheckAsync(BrokerHarness.Agent, granted.Lease.Id)).Refusal);
        Assert.Equal(BrokerRefusal.Unavailable, Refused(await broken.LeaseAsync(BrokerHarness.GitHub())).Reason);
    }
}
