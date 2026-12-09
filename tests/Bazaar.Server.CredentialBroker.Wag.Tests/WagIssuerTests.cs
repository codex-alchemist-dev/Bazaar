using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Cdax.Identity.Signing;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.CredentialBroker.Wag.Tests;

public sealed class WagIssuerTests : IDisposable
{
    private sealed class FakeKeys : ISigningKeyService, IDisposable
    {
        private readonly Dictionary<string, List<ECDsa>> _byPurpose = [];

        public List<string> SignedPurposes { get; } = [];

        public bool HasPurpose(string purpose) => _byPurpose.ContainsKey(purpose);

        public Task<SigningKeyInfo> CreateAsync(string purpose, SigningAlgorithm algorithm, string actor, CancellationToken ct)
        {
            if (_byPurpose.ContainsKey(purpose))
            {
                throw new SigningKeyException(SigningFailure.AlreadyExists);
            }

            _byPurpose[purpose] = [ECDsa.Create(ECCurve.NamedCurves.nistP256)];
            return GetPublicKeyAsync(purpose, actor, ct);
        }

        public Task<SigningKeyInfo> RotateAsync(string purpose, string actor, CancellationToken ct)
        {
            _byPurpose[purpose].Add(ECDsa.Create(ECCurve.NamedCurves.nistP256));
            return GetPublicKeyAsync(purpose, actor, ct);
        }

        public Task<SigningResult> SignAsync(string purpose, ReadOnlyMemory<byte> data, string actor, CancellationToken ct)
        {
            SignedPurposes.Add(purpose);
            var keys = Find(purpose);
            var sig = keys[^1].SignData(data.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return Task.FromResult(new SigningResult(purpose, keys.Count, SigningAlgorithm.EcdsaP256Sha256, sig));
        }

        public Task<bool> VerifyAsync(string purpose, ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> signature, int? version, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<SigningKeyInfo> GetPublicKeyAsync(string purpose, string actor, CancellationToken ct)
        {
            var keys = Find(purpose);
            return Task.FromResult(Info(purpose, keys.Count, keys[^1]));
        }

        public Task<IReadOnlyList<SigningKeyInfo>> ListAsync(string purpose, string actor, CancellationToken ct) =>
            throw new NotSupportedException();

        public ECDsa Public(string purpose) => Find(purpose)[^1];

        public void Dispose()
        {
            foreach (var k in _byPurpose.Values.SelectMany(v => v))
            {
                k.Dispose();
            }
        }

        private List<ECDsa> Find(string purpose) =>
            _byPurpose.TryGetValue(purpose, out var keys) ? keys : throw new SigningKeyException(SigningFailure.NoSuchKey);

        private static SigningKeyInfo Info(string purpose, int version, ECDsa key) =>
            new(purpose, version, SigningAlgorithm.EcdsaP256Sha256, key.ExportSubjectPublicKeyInfo(), "fp", DateTimeOffset.UnixEpoch, null);
    }

    private sealed class Audit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public bool Fail { get; set; }

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            if (Fail)
            {
                throw new InvalidOperationException("audit down");
            }

            Entries.Add(e);
            return Task.CompletedTask;
        }
    }

    private sealed class Claims : IWagClaimSource
    {
        public ValueTask<WagOptionalClaims> GetClaimsAsync(string agentId, CancellationToken ct) =>
            ValueTask.FromResult(new WagOptionalClaims("Charles", ["dev", "reviewer"]));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string _asIssuer = "https://as.example.test";
    private readonly FakeKeys _keys = new();
    private readonly Audit _audit = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));

    public void Dispose() => _keys.Dispose();

    private static WagOptions On(Func<WagOptions, WagOptions>? tweak = null)
    {
        var o = new WagOptions { Enabled = true, Issuer = "https://bazaar.example.test/wag" };
        return tweak is null ? o : tweak(o);
    }

    private WagIssuer Issuer(WagOptions options, bool withKeys = true, bool withAudit = true) =>
        new(options, withKeys ? _keys : null, withAudit ? _audit : null, new Claims(), _clock);

    private static WagIssueRequest Req(string agent = "a-1") => new(agent, _asIssuer, "https://api.example.test/", ["read", "write"]);

    private static (JsonElement Header, JsonElement Claims, byte[] Signature, string Input) Split(string jws)
    {
        var parts = jws.Split('.');
        Assert.Equal(3, parts.Length);
        return (
            JsonElement.Parse(Base64Url.DecodeFromChars(parts[0])),
            JsonElement.Parse(Base64Url.DecodeFromChars(parts[1])),
            Base64Url.DecodeFromChars(parts[2]),
            parts[0] + "." + parts[1]);
    }

    [Fact]
    public async Task Header_and_claims_have_the_specified_shape()
    {
        var r = await Issuer(On()).IssueAsync(Req(), Ct);
        Assert.True(r.Ok);
        var (h, c, _, _) = Split(r.Assertion!);
        Assert.Equal("oauth-wag+jwt", h.GetProperty("typ").GetString());
        Assert.Equal("ES256", h.GetProperty("alg").GetString());
        Assert.Equal("1", h.GetProperty("kid").GetString());
        Assert.Equal(3, h.EnumerateObject().Count());
        Assert.Equal("https://bazaar.example.test/wag", c.GetProperty("iss").GetString());
        Assert.Equal("agent/a-1", c.GetProperty("sub").GetString());
        Assert.Equal(_asIssuer, c.GetProperty("aud").GetString());
        Assert.Equal(1_800_000_000, c.GetProperty("iat").GetInt64());
        Assert.Equal(1_800_000_060, c.GetProperty("exp").GetInt64());
        Assert.Equal("read write", c.GetProperty("scope").GetString());
        Assert.Equal(r.JwtId, c.GetProperty("jti").GetString());
        Assert.False(c.TryGetProperty("nickname", out _));
        Assert.False(c.TryGetProperty("roles", out _));
    }

    [Fact]
    public async Task No_scope_claim_without_scopes()
    {
        var r = await Issuer(On()).IssueAsync(new WagIssueRequest("a-1", _asIssuer), Ct);
        Assert.False(Split(r.Assertion!).Claims.TryGetProperty("scope", out _));
    }

    [Fact]
    public async Task Signature_verifies_against_the_wag_public_key_and_only_that_purpose_signs()
    {
        var r = await Issuer(On()).IssueAsync(Req(), Ct);
        var (_, _, sig, input) = Split(r.Assertion!);
        Assert.Equal(64, sig.Length);
        Assert.True(_keys.Public("wag").VerifyData(Encoding.ASCII.GetBytes(input), sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        Assert.False(_keys.Public("wag").VerifyData(Encoding.ASCII.GetBytes(input + "x"), sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        Assert.All(_keys.SignedPurposes, p => Assert.Equal("wag", p));
    }

    [Fact]
    public async Task Kid_follows_a_rotation()
    {
        var issuer = Issuer(On());
        await issuer.IssueAsync(Req(), Ct);
        await _keys.RotateAsync("wag", "owner", Ct);
        var r = await issuer.IssueAsync(Req(), Ct);
        Assert.Equal("2", Split(r.Assertion!).Header.GetProperty("kid").GetString());
        Assert.Equal(2, r.KeyVersion);
    }

    [Fact]
    public async Task Lifetime_above_the_ceiling_is_refused_not_clamped()
    {
        var r = await Issuer(On(o => o with { AssertionSeconds = 301 })).IssueAsync(Req(), Ct);
        Assert.Equal(WagRefusal.OptionsInvalid, r.Refusal);
        Assert.Null(r.Assertion);
        Assert.False(_keys.HasPurpose("wag"));
        Assert.Equal(WagRefusal.OptionsInvalid, (await Issuer(On(o => o with { AssertionSeconds = 0 })).IssueAsync(Req(), Ct)).Refusal);
        Assert.True((await Issuer(On(o => o with { AssertionSeconds = 300 })).IssueAsync(Req(), Ct)).Ok);
    }

    [Fact]
    public async Task Disabled_refuses_and_creates_no_key()
    {
        var r = await Issuer(new WagOptions { Issuer = "https://bazaar.example.test" }).IssueAsync(Req(), Ct);
        Assert.Equal(WagRefusal.Disabled, r.Refusal);
        Assert.False(_keys.HasPurpose("wag"));
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://bazaar.example.test")]
    [InlineData("https://bazaar.example.test/?a=1")]
    [InlineData("https://bazaar.example.test/#frag")]
    [InlineData("not a url")]
    public async Task Missing_or_bad_issuer_refuses(string? issuer)
    {
        var r = await Issuer(On(o => o with { Issuer = issuer })).IssueAsync(Req(), Ct);
        Assert.Equal(WagRefusal.IssuerInvalid, r.Refusal);
    }

    [Fact]
    public async Task Missing_signing_service_or_audit_log_refuses()
    {
        Assert.Equal(WagRefusal.SigningUnavailable, (await Issuer(On(), withKeys: false).IssueAsync(Req(), Ct)).Refusal);
        Assert.Equal(WagRefusal.SigningUnavailable, (await Issuer(On(), withAudit: false).IssueAsync(Req(), Ct)).Refusal);
    }

    [Fact]
    public async Task A_failing_audit_log_releases_no_assertion()
    {
        _audit.Fail = true;
        var r = await Issuer(On()).IssueAsync(Req(), Ct);
        Assert.Equal(WagRefusal.SigningUnavailable, r.Refusal);
        Assert.Null(r.Assertion);
    }

    [Fact]
    public async Task Jti_is_unique_across_assertions()
    {
        var issuer = Issuer(On(o => o with { MaxAssertionsPerMinute = 600 }));
        var ids = new HashSet<string>();
        for (var i = 0; i < 200; i++)
        {
            Assert.True(ids.Add((await issuer.IssueAsync(Req(), Ct)).JwtId!));
        }
    }

    [Fact]
    public async Task Nickname_and_roles_need_both_the_option_and_the_request()
    {
        var both = new WagIssueRequest("a-1", _asIssuer, null, null, IncludeNickname: true, IncludeRoles: true);
        var optionOff = (await Issuer(On()).IssueAsync(both, Ct)).Assertion!;
        Assert.False(Split(optionOff).Claims.TryGetProperty("nickname", out _));
        Assert.False(Split(optionOff).Claims.TryGetProperty("roles", out _));

        var on = On(o => o with { IncludeNickname = true, IncludeRoles = true });
        var requestOff = (await Issuer(on).IssueAsync(new WagIssueRequest("a-1", _asIssuer), Ct)).Assertion!;
        Assert.False(Split(requestOff).Claims.TryGetProperty("nickname", out _));

        var c = Split((await Issuer(on).IssueAsync(both, Ct)).Assertion!).Claims;
        Assert.Equal("Charles", c.GetProperty("nickname").GetString());
        Assert.Equal(["dev", "reviewer"], c.GetProperty("roles").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.True(JsonElement.Parse(_audit.Entries[^1].Payload).GetProperty("nickname").GetBoolean());
    }

    [Fact]
    public async Task Audit_records_the_digest_never_the_assertion()
    {
        var r = await Issuer(On()).IssueAsync(Req(), Ct);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(WagIssuer.AuditKind, entry.Kind);
        Assert.DoesNotContain(r.Assertion!, entry.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain(r.Assertion!.Split('.')[2], entry.Payload, StringComparison.Ordinal);
        var p = JsonElement.Parse(entry.Payload);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(r.Assertion!))), p.GetProperty("digest").GetString());
        Assert.Equal(WagConstants.SpecRevision, p.GetProperty("spec").GetString());
        Assert.Equal("https://api.example.test/", p.GetProperty("resource").GetString());
    }

    [Fact]
    public async Task Rate_cap_refuses_per_audience_and_recovers_after_a_minute()
    {
        var issuer = Issuer(On(o => o with { MaxAssertionsPerMinute = 2 }));
        Assert.True((await issuer.IssueAsync(Req(), Ct)).Ok);
        Assert.True((await issuer.IssueAsync(Req(), Ct)).Ok);
        Assert.Equal(WagRefusal.RateLimited, (await issuer.IssueAsync(Req(), Ct)).Refusal);
        Assert.True((await issuer.IssueAsync(new WagIssueRequest("a-1", "https://other.example.test"), Ct)).Ok);
        _clock.Advance(TimeSpan.FromSeconds(61));
        Assert.True((await issuer.IssueAsync(Req(), Ct)).Ok);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a b")]
    [InlineData("a\nb")]
    public async Task Bad_agent_ids_are_refused(string agent) =>
        Assert.Equal(WagRefusal.InvalidRequest, (await Issuer(On()).IssueAsync(Req(agent), Ct)).Refusal);

    [Fact]
    public async Task Bad_audience_resource_and_scopes_are_refused()
    {
        var issuer = Issuer(On());
        Assert.Equal(WagRefusal.InvalidRequest, (await issuer.IssueAsync(new WagIssueRequest("a", "http://as.example.test"), Ct)).Refusal);
        Assert.Equal(WagRefusal.InvalidRequest, (await issuer.IssueAsync(new WagIssueRequest("a", _asIssuer, "nope"), Ct)).Refusal);
        Assert.Equal(WagRefusal.InvalidRequest, (await issuer.IssueAsync(new WagIssueRequest("a", _asIssuer, null, ["a b"]), Ct)).Refusal);
    }

    [Fact]
    public void Options_default_to_the_documented_values_and_parse_from_configuration()
    {
        var d = new WagOptions();
        Assert.False(d.Enabled);
        Assert.Equal(60, d.AssertionSeconds);
        Assert.Equal(30, d.MaxAssertionsPerMinute);
        Assert.False(d.IncludeNickname || d.IncludeRoles || d.PublishMetadata);
        var values = new Dictionary<string, string> { ["Enabled"] = "true", ["Issuer"] = "https://x.example.test", ["AssertionSeconds"] = "abc" };
        var parsed = WagOptions.FromValues(k => values.GetValueOrDefault(k));
        Assert.True(parsed.Enabled);
        Assert.Equal(WagRefusal.OptionsInvalid, parsed.Check()!.Value.Refusal);
        Assert.Null(WagOptions.FromValues(k => k is "Enabled" ? "true" : k is "Issuer" ? "https://x.example.test" : null).Check());
    }
}
