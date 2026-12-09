using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Bazaar.Server.CredentialBroker.Wag.FakeAs;
using Bazaar.Server.Identity;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.KillSwitch;
using Cdax.Identity.Signing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CredentialBroker.Wag.Tests;

/// <summary>
/// The WAG lease kind end to end: the real <c>CredentialBroker</c> (built by its own registration) with the real handler, the real
/// <see cref="WagIssuer"/> signing through an in-memory <see cref="ISigningKeyService"/>, the real token client, and the loopback fake AS.
/// </summary>
public sealed class WagBrokerEndToEndTests : IAsyncLifetime
{
    private const string _bazaarIssuer = "https://bazaar.example.test/wag";
    private const string _resource = "https://rs.test.example/api";
    private const string _service = "acme-as";
    private const string _agent = "agent-1";

    private readonly InMemorySigningKeys _keys = new();
    private readonly CapturingAudit _audit = new();
    private readonly MemoryKillSwitch _kill = new();
    private readonly MemoryGrantSource _baseGrants = new();
    private readonly InMemoryCredentialDirectory _directory = new();
    private readonly InMemoryWagGrantStore _details = new();
    private readonly RecordingIssuerHolder _issued = new();
    private FakeWagAuthorizationServer _as = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        // The wag key is created up front so the fake AS can be given its public half as the trusted JWK Set (the paste-only mode of doc 97).
        await _keys.CreateAsync(WagConstants.SigningPurpose, SigningAlgorithm.EcdsaP256Sha256, "test", Ct);
        var p = _keys.Public(WagConstants.SigningPurpose).ExportParameters(false);
        var jwk = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["keys"] = new[]
            {
                new Dictionary<string, object>
                {
                    ["kty"] = "EC", ["crv"] = "P-256", ["kid"] = "1", ["alg"] = "ES256", ["use"] = "sig",
                    ["x"] = Base64Url.EncodeToString(p.Q.X!), ["y"] = Base64Url.EncodeToString(p.Q.Y!),
                },
            },
        });
        _as = await FakeWagAuthorizationServer.StartAsync(
            new FakeWagAsOptions
            {
                Issuer = "https://as.test.example",
                TrustedIssuers = [new FakeWagTrustedIssuer(_bazaarIssuer, jwk)],
                AllowedScopes = new HashSet<string>(StringComparer.Ordinal) { "repo:read", "issues:write" },
                AcceptedResources = [_resource],
            },
            Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _as.DisposeAsync();
        _keys.Dispose();
    }

    private WagGrantDetail Detail(bool nickname = false, bool roles = false, string[]? scopes = null, string[]? resources = null) =>
        new(_as.Issuer, _as.TokenEndpoint, resources ?? [_resource], scopes ?? ["repo:read", "issues:write"], nickname, roles);

    private void GrantAgent(string agent, WagGrantDetail? detail = null)
    {
        _baseGrants.Grants[(agent, _service)] = new AgentGrant(CredentialKind.OAuth, 0, [], new Dictionary<string, string>());
        _directory.Add(agent, _service, new CredentialId(Guid.NewGuid()));
        var id = Guid.NewGuid();
        _details.Bind(id, agent, _service);
        _details.SaveAsync(id, detail ?? Detail(), Ct).GetAwaiter().GetResult();
    }

    private ServiceProvider Build(Dictionary<string, string?>? config = null, bool withModule = true, IWagClaimSource? claims = null, IWagGrantStore? store = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["Bazaar:Wag:Enabled"] = "true",
            ["Bazaar:Wag:Issuer"] = _bazaarIssuer,
            ["Bazaar:Wag:AllowLoopbackHttp"] = "true",
        };
        foreach (var (k, v) in config ?? [])
        {
            values[k] = v;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IAuditLog>(_audit);
        services.AddSingleton<ICredentialLeaseStore>(new MemoryLeaseStore());
        services.AddSingleton<ICredentialDirectory>(_directory);
        services.AddSingleton<IAgentGrantSource>(_baseGrants);
        services.AddSingleton<Bazaar.Server.Identity.GitHubApp.IGitHubAppTokenPort, NoGitHub>();
        services.AddSingleton<IKillSwitchReader>(_kill);
        services.AddSingleton<IBrokerRevocationStore, MemoryRevocations>();
        services.AddSingleton<IAgentStateReader, CleanAgents>();
        if (withModule)
        {
            // Registered before the component (which only TryAdds) so the real issuer is wrapped by a recorder and the store/claims are the test's.
            services.AddSingleton<ISigningKeyService>(_keys);
            services.AddSingleton<IWagGrantStore>(store ?? _details);
            if (claims is not null)
            {
                services.AddSingleton(claims);
            }

            services.AddSingleton<IWagIssuer>(sp => new RecordingIssuer(
                new WagIssuer(sp.GetRequiredService<WagOptions>(), _keys, _audit, sp.GetService<IWagClaimSource>(), sp.GetRequiredService<TimeProvider>()), _issued));
            new CredentialBrokerWagComponent().AddServices(services, configuration);
        }

        services.AddBazaarCredentialBroker();
        return services.BuildServiceProvider();
    }

    private static BrokerLeaseRequest Lease(string agent = _agent, string resource = _resource, params string[] scopes) =>
        new(agent, _service, "read the acme api", null, WagLeaseKindHandler.LeaseKind, [resource], scopes.ToDictionary(s => s, _ => "scope"));

    private static async Task<LeaseGranted> Granted(ICredentialBroker broker, BrokerLeaseRequest request) =>
        Assert.IsType<LeaseGranted>(await broker.LeaseAsync(request, Ct));

    private static BrokerRefusal Refused(LeaseOutcome outcome) => Assert.IsType<LeaseRefused>(outcome).Reason;

    private static JsonElement Claims(string jws) => JsonElement.Parse(Base64Url.DecodeFromChars(jws.Split('.')[1]));

    [Fact]
    public async Task A_lease_is_granted_with_the_access_token_and_the_as_saw_the_issuer_and_subject()
    {
        GrantAgent(_agent);
        await using var sp = Build();
        var broker = sp.GetRequiredService<ICredentialBroker>();

        var granted = await Granted(broker, Lease());

        using var token = granted.Token;
        Assert.NotNull(token);
        Assert.Equal(WagConstants.LeaseKindId, granted.Lease.Kind.Id);
        Assert.Equal(_resource, granted.Lease.Target);
        var issued = Assert.Single(_as.IssuedTokens);
        Assert.Equal(_resource, issued.Audience);
        Assert.Contains((_bazaarIssuer, "agent/" + _agent), _as.SeenAgents);
        Assert.True((await broker.CheckAsync(_agent, granted.Lease.Id, Ct)).IsValid);
        Assert.Contains(_audit.Entries, e => e.Kind == WagIssuer.AuditKind);
        Assert.DoesNotContain(issued.AccessToken, granted.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_the_as_has_never_seen_is_accepted_and_no_scope_means_the_grant_scopes()
    {
        GrantAgent("agent-1");
        GrantAgent("agent-2");
        await using var sp = Build();
        var broker = sp.GetRequiredService<ICredentialBroker>();

        await Granted(broker, Lease("agent-1"));
        await Granted(broker, Lease("agent-2", scopes: "repo:read"));

        Assert.Equal(2, _as.SeenAgents.Count);
        Assert.Contains((_bazaarIssuer, "agent/agent-2"), _as.SeenAgents);
        Assert.Equal("repo:read issues:write", Claims(_issued.Assertions[0]).GetProperty("scope").GetString());
        Assert.Equal("repo:read", Claims(_issued.Assertions[1]).GetProperty("scope").GetString());
    }

    [Fact]
    public async Task A_resource_or_scope_outside_the_grant_is_refused_exceeds_grant_and_nothing_is_minted()
    {
        GrantAgent(_agent, Detail(scopes: ["repo:read"]));
        await using var sp = Build();
        var broker = sp.GetRequiredService<ICredentialBroker>();

        Assert.Equal(BrokerRefusal.ExceedsGrant, Refused(await broker.LeaseAsync(Lease(resource: "https://other.test.example/api"), Ct)));
        Assert.Equal(BrokerRefusal.ExceedsGrant, Refused(await broker.LeaseAsync(Lease(scopes: "issues:write"), Ct)));
        Assert.Equal(BrokerRefusal.ExceedsGrant, Refused(await broker.LeaseAsync(Lease(scopes: ["repo:read", "issues:write"]), Ct)));

        Assert.Empty(_issued.Assertions);
        Assert.Equal(0, _as.TokensIssued);
    }

    [Fact]
    public async Task No_base_grant_is_refused_no_grant_and_a_base_grant_without_detail_exceeds_it()
    {
        await using var sp = Build();
        var broker = sp.GetRequiredService<ICredentialBroker>();
        Assert.Equal(BrokerRefusal.NoGrant, Refused(await broker.LeaseAsync(Lease(), Ct)));

        _baseGrants.Grants[(_agent, _service)] = new AgentGrant(CredentialKind.OAuth, 0, [], new Dictionary<string, string>());
        _directory.Add(_agent, _service, new CredentialId(Guid.NewGuid()));
        Assert.Equal(BrokerRefusal.ExceedsGrant, Refused(await broker.LeaseAsync(Lease(), Ct)));

        _baseGrants.Grants[(_agent, _service)] = new AgentGrant(CredentialKind.AppKey, 1, [], new Dictionary<string, string>());
        Assert.Equal(BrokerRefusal.ExceedsGrant, Refused(await broker.LeaseAsync(Lease(), Ct)));
        Assert.Equal(0, _as.TokensIssued);
    }

    [Fact]
    public async Task The_kill_switch_refuses_and_a_revoked_base_grant_loses_its_detail()
    {
        GrantAgent(_agent);
        await using var sp = Build();
        var broker = sp.GetRequiredService<ICredentialBroker>();

        _kill.Frozen.Add(_agent);
        Assert.Equal(BrokerRefusal.KillSwitch, Refused(await broker.LeaseAsync(Lease(), Ct)));
        _kill.Frozen.Clear();
        _details.Revoke(_agent, _service);
        Assert.Equal(BrokerRefusal.ExceedsGrant, Refused(await broker.LeaseAsync(Lease(), Ct)));
        Assert.Equal(0, _as.TokensIssued);
    }

    [Fact]
    public async Task With_the_module_disabled_or_absent_the_kind_is_refused_unavailable()
    {
        GrantAgent(_agent);
        await using (var off = Build(new() { ["Bazaar:Wag:Enabled"] = "false" }))
        {
            Assert.Equal(BrokerRefusal.Unavailable, Refused(await off.GetRequiredService<ICredentialBroker>().LeaseAsync(Lease(), Ct)));
            Assert.Empty(off.GetServices<IBrokerLeaseKindHandler>());
        }

        await using var absent = Build(withModule: false);
        Assert.Equal(BrokerRefusal.Unavailable, Refused(await absent.GetRequiredService<ICredentialBroker>().LeaseAsync(Lease(), Ct)));
        Assert.Equal(0, _as.TokensIssued);
    }

    [Fact]
    public async Task With_no_grant_store_the_default_fails_closed_unavailable()
    {
        GrantAgent(_agent);
        await using var sp = Build(store: new UnavailableWagGrantStore());

        Assert.Equal(BrokerRefusal.Unavailable, Refused(await sp.GetRequiredService<ICredentialBroker>().LeaseAsync(Lease(), Ct)));
    }

    private sealed class Claims3 : IWagClaimSource
    {
        public ValueTask<WagOptionalClaims> GetClaimsAsync(string agentId, CancellationToken ct) =>
            ValueTask.FromResult(new WagOptionalClaims("Charles", ["dev"]));
    }

    [Fact]
    public async Task Nickname_and_roles_are_absent_by_default_and_need_both_the_grant_and_the_option()
    {
        // The grant asks for both, the option is off: absent.
        GrantAgent(_agent, Detail(nickname: true, roles: true));
        await using (var sp = Build(claims: new Claims3()))
        {
            await Granted(sp.GetRequiredService<ICredentialBroker>(), Lease());
        }

        // The option is on, the grant does not ask: absent.
        GrantAgent(_agent, Detail());
        await using (var sp = Build(new() { ["Bazaar:Wag:IncludeNickname"] = "true", ["Bazaar:Wag:IncludeRoles"] = "true" }, claims: new Claims3()))
        {
            await Granted(sp.GetRequiredService<ICredentialBroker>(), Lease());
        }

        // Both on: present.
        GrantAgent(_agent, Detail(nickname: true, roles: true));
        await using (var sp = Build(new() { ["Bazaar:Wag:IncludeNickname"] = "true", ["Bazaar:Wag:IncludeRoles"] = "true" }, claims: new Claims3()))
        {
            await Granted(sp.GetRequiredService<ICredentialBroker>(), Lease());
        }

        Assert.False(Claims(_issued.Assertions[0]).TryGetProperty("nickname", out _));
        Assert.False(Claims(_issued.Assertions[0]).TryGetProperty("roles", out _));
        Assert.False(Claims(_issued.Assertions[1]).TryGetProperty("nickname", out _));
        Assert.False(Claims(_issued.Assertions[1]).TryGetProperty("roles", out _));
        Assert.Equal("Charles", Claims(_issued.Assertions[2]).GetProperty("nickname").GetString());
        Assert.Equal("dev", Claims(_issued.Assertions[2]).GetProperty("roles")[0].GetString());
    }

    [Fact]
    public async Task The_assertion_lives_sixty_seconds_and_the_lease_never_outlives_the_access_token()
    {
        GrantAgent(_agent);
        await using var sp = Build();

        var granted = await Granted(sp.GetRequiredService<ICredentialBroker>(), Lease());
        granted.Token?.Dispose();

        var claims = Claims(_issued.Assertions[0]);
        var iat = claims.GetProperty("iat").GetInt64();
        var exp = claims.GetProperty("exp").GetInt64();
        Assert.Equal(60, exp - iat);
        var token = Assert.Single(_as.IssuedTokens);
        // The fake AS lets a token outlive its assertion by at most its documented five seconds of slack; the lease is capped by what the AS stated.
        Assert.True(token.ExpiresAtUnix <= exp + 5);
        Assert.True(granted.Lease.ExpiresAt <= DateTimeOffset.FromUnixTimeSeconds(token.ExpiresAtUnix).AddSeconds(1));
        Assert.True(granted.Lease.ExpiresAt <= DateTimeOffset.FromUnixTimeSeconds(exp + 5).AddSeconds(1));
    }

    [Fact]
    public async Task An_as_refusal_is_a_mint_failure_that_carries_no_assertion_or_token_text()
    {
        GrantAgent(_agent, Detail(scopes: ["not:allowed"]));
        await using var sp = Build();

        var outcome = Assert.IsType<LeaseRefused>(await sp.GetRequiredService<ICredentialBroker>().LeaseAsync(Lease(), Ct));

        Assert.Equal(BrokerRefusal.MintFailed, outcome.Reason);
        Assert.DoesNotContain(_issued.Assertions[0], outcome.Detail, StringComparison.Ordinal);
        Assert.Equal(0, _as.TokensIssued);
    }

    [Fact]
    public async Task An_as_that_cannot_be_reached_is_unavailable()
    {
        GrantAgent(_agent, Detail() with { TokenEndpoint = new Uri("http://127.0.0.1:1/token") });
        await using var sp = Build();

        Assert.Equal(BrokerRefusal.Unavailable, Refused(await sp.GetRequiredService<ICredentialBroker>().LeaseAsync(Lease(), Ct)));
    }

    [Fact]
    public async Task Plain_http_to_loopback_needs_the_option()
    {
        GrantAgent(_agent);
        await using var sp = Build(new() { ["Bazaar:Wag:AllowLoopbackHttp"] = "false" });

        Assert.Equal(BrokerRefusal.MintFailed, Refused(await sp.GetRequiredService<ICredentialBroker>().LeaseAsync(Lease(), Ct)));
        Assert.Equal(0, _as.TokensIssued);
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://a.test.example/x|https://b.test.example/x")]
    [InlineData("not a uri")]
    [InlineData("/relative")]
    [InlineData("https://a.test.example/x#frag")]
    public void A_request_must_name_exactly_one_absolute_resource(string joined)
    {
        var resources = joined.Length == 0 ? [] : joined.Split('|');
        var handler = new WagLeaseKindHandler(new InMemoryWagGrantStore(), null!, null!);
        var request = new BrokerLeaseRequest(_agent, _service, "p", null, WagLeaseKindHandler.LeaseKind, resources, new Dictionary<string, string>());

        Assert.Equal(BrokerRefusal.Malformed, handler.ValidateRequest(request)!.Reason);
    }

    [Fact]
    public void A_scope_with_whitespace_is_malformed_and_a_well_formed_request_passes()
    {
        var handler = new WagLeaseKindHandler(new InMemoryWagGrantStore(), null!, null!);
        BrokerLeaseRequest With(string scope) =>
            new(_agent, _service, "p", null, WagLeaseKindHandler.LeaseKind, [_resource], new Dictionary<string, string> { [scope] = "scope" });

        Assert.Equal(BrokerRefusal.Malformed, handler.ValidateRequest(With("a b"))!.Reason);
        Assert.Equal(BrokerRefusal.Malformed, handler.ValidateRequest(With(""))!.Reason);
        Assert.Null(handler.ValidateRequest(With("repo:read")));
        Assert.Equal("wag-token:", handler.ScopePrefix);
    }

    private sealed class RecordingIssuerHolder
    {
        public List<string> Assertions { get; } = [];
    }

    private sealed class RecordingIssuer(IWagIssuer inner, RecordingIssuerHolder holder) : IWagIssuer
    {
        public async ValueTask<WagIssueResult> IssueAsync(WagIssueRequest request, CancellationToken ct)
        {
            var result = await inner.IssueAsync(request, ct);
            if (result.Assertion is not null)
            {
                holder.Assertions.Add(result.Assertion);
            }

            return result;
        }
    }
}
