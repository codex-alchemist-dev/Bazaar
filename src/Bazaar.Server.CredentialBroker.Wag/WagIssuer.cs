using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Cdax.Identity.Signing;

namespace Bazaar.Server.CredentialBroker.Wag;

/// <summary>
/// Mints a WAG assertion (doc 97 items 2, 4 and 6): a compact JWS signed ES256 through Identity's <see cref="ISigningKeyService"/> under
/// the <c>wag</c> purpose only. It never sees a private key, never falls back to another key, never stores an assertion, and audits by the
/// digest of the assertion. A missing signing service or audit log refuses (fail closed).
/// </summary>
public sealed class WagIssuer : IWagIssuer
{
    /// <summary>The audit kind written for each minted assertion.</summary>
    public const string AuditKind = "wag.assertion.issued";

    private const string _actor = "wag";
    private readonly WagOptions _options;
    private readonly ISigningKeyService? _keys;
    private readonly IAuditLog? _audit;
    private readonly IWagClaimSource _claims;
    private readonly TimeProvider _clock;
    private readonly Dictionary<string, Queue<DateTimeOffset>> _recent = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>Creates the issuer. A null <paramref name="keys"/> or <paramref name="audit"/> makes every call refuse.</summary>
    public WagIssuer(WagOptions options, ISigningKeyService? keys, IAuditLog? audit, IWagClaimSource? claims = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _keys = keys;
        _audit = audit;
        _claims = claims ?? new NoWagClaims();
        _clock = clock ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async ValueTask<WagIssueResult> IssueAsync(WagIssueRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_options.Check() is { } bad)
        {
            return WagIssueResult.Refused(bad.Refusal, bad.Reason);
        }

        if (_keys is null || _audit is null)
        {
            return WagIssueResult.Refused(WagRefusal.SigningUnavailable, "The signing service or the audit log is not registered.");
        }

        if (Validate(request) is { } invalid)
        {
            return WagIssueResult.Refused(WagRefusal.InvalidRequest, invalid);
        }

        if (!TryTake(request.Audience))
        {
            return WagIssueResult.Refused(WagRefusal.RateLimited, "Bazaar:Wag:MaxAssertionsPerMinute is used up for this audience.");
        }

        var claims = WagOptionalClaims.None;
        var wantNickname = request.IncludeNickname && _options.IncludeNickname;
        var wantRoles = request.IncludeRoles && _options.IncludeRoles;
        if (wantNickname || wantRoles)
        {
            claims = await _claims.GetClaimsAsync(request.AgentId, ct).ConfigureAwait(false);
        }

        try
        {
            // The key version goes in the header, so read the live version first and re-check it after signing: a rotation in between
            // would make kid disagree with the signature, so it is retried once and then refused.
            for (var attempt = 0; attempt < 2; attempt++)
            {
                await EnsureKeyAsync(ct).ConfigureAwait(false);
                var live = await _keys.GetPublicKeyAsync(WagConstants.SigningPurpose, _actor, ct).ConfigureAwait(false);
                if (live.Algorithm != SigningAlgorithm.EcdsaP256Sha256)
                {
                    return WagIssueResult.Refused(WagRefusal.SigningUnavailable, "The wag key is not ECDSA P-256; ES256 is the only algorithm.");
                }

                var now = _clock.GetUtcNow();
                var exp = now.AddSeconds(_options.AssertionSeconds);
                var jti = NewJwtId();
                var signingInput = BuildSigningInput(live.Version, request, claims, wantNickname, wantRoles, now, exp, jti);
                var signed = await _keys.SignAsync(WagConstants.SigningPurpose, Encoding.ASCII.GetBytes(signingInput), _actor, ct).ConfigureAwait(false);
                if (signed.Version != live.Version)
                {
                    continue;
                }

                if (signed.Algorithm != SigningAlgorithm.EcdsaP256Sha256 || signed.Signature.Length != 64)
                {
                    return WagIssueResult.Refused(WagRefusal.SigningUnavailable, "The signing service did not return an ES256 (P1363) signature.");
                }

                var assertion = signingInput + "." + Base64Url.EncodeToString(signed.Signature);
                var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(assertion)));
                await _audit.AppendAsync(
                    new AuditEntry(now, _actor, AuditKind, AuditPayload(request, jti, live.Version, digest, exp, wantNickname, wantRoles)), ct).ConfigureAwait(false);
                return new WagIssueResult
                {
                    Assertion = assertion,
                    JwtId = jti,
                    KeyVersion = live.Version,
                    Digest = digest,
                    ExpiresAt = exp,
                };
            }

            return WagIssueResult.Refused(WagRefusal.SigningUnavailable, "The wag key rotated during signing; try again.");
        }
        catch (SigningKeyException ex)
        {
            return WagIssueResult.Refused(WagRefusal.SigningUnavailable, $"The signing service refused: {ex.Reason}.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The audit log failed (or similar): the assertion is dropped unseen, so nothing unaudited leaves.
            return WagIssueResult.Refused(WagRefusal.SigningUnavailable, "The audit log or the signing service failed; no assertion was released.");
        }
    }

    private async Task EnsureKeyAsync(CancellationToken ct)
    {
        try
        {
            await _keys!.GetPublicKeyAsync(WagConstants.SigningPurpose, _actor, ct).ConfigureAwait(false);
        }
        catch (SigningKeyException ex) when (ex.Reason == SigningFailure.NoSuchKey)
        {
            try
            {
                await _keys!.CreateAsync(WagConstants.SigningPurpose, SigningAlgorithm.EcdsaP256Sha256, _actor, ct).ConfigureAwait(false);
            }
            catch (SigningKeyException ex2) when (ex2.Reason == SigningFailure.AlreadyExists)
            {
                // Another caller created it first.
            }
        }
    }

    private static string? Validate(WagIssueRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.AgentId) || r.AgentId.Length > 128 || r.AgentId.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            return "AgentId must be 1 to 128 characters with no whitespace or control characters.";
        }

        if (!WagOptions.IsValidIssuer(r.Audience))
        {
            return "Audience must be an https URL with no query or fragment.";
        }

        if (r.Resource is not null && (!Uri.TryCreate(r.Resource, UriKind.Absolute, out var res) || res.Fragment.Length > 0))
        {
            return "Resource must be an absolute URI with no fragment.";
        }

        if (r.Scopes is not null && r.Scopes.Any(s => string.IsNullOrEmpty(s) || s.Any(c => c <= ' ' || c == '"' || c == '\\' || c > '~')))
        {
            return "A scope must be a non-empty token with no whitespace.";
        }

        return null;
    }

    private bool TryTake(string audience)
    {
        var now = _clock.GetUtcNow();
        lock (_gate)
        {
            if (!_recent.TryGetValue(audience, out var queue))
            {
                _recent[audience] = queue = new Queue<DateTimeOffset>();
            }

            while (queue.Count > 0 && now - queue.Peek() >= TimeSpan.FromMinutes(1))
            {
                queue.Dequeue();
            }

            if (queue.Count >= _options.MaxAssertionsPerMinute)
            {
                return false;
            }

            queue.Enqueue(now);
            return true;
        }
    }

    private static string NewJwtId() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));

    private string BuildSigningInput(
        int keyVersion,
        WagIssueRequest request,
        WagOptionalClaims claims,
        bool wantNickname,
        bool wantRoles,
        DateTimeOffset iat,
        DateTimeOffset exp,
        string jti)
    {
        var header = Write(w =>
        {
            w.WriteString("typ", WagConstants.AssertionType);
            w.WriteString("alg", WagConstants.Algorithm);
            w.WriteString("kid", keyVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
        });
        var body = Write(w =>
        {
            w.WriteString("iss", _options.Issuer);
            w.WriteString("sub", WagConstants.SubjectPrefix + request.AgentId);
            w.WriteString("aud", request.Audience);
            w.WriteNumber("exp", exp.ToUnixTimeSeconds());
            w.WriteNumber("iat", iat.ToUnixTimeSeconds());
            w.WriteString("jti", jti);
            if (request.Scopes is { Count: > 0 })
            {
                w.WriteString("scope", string.Join(' ', request.Scopes));
            }

            if (wantNickname && !string.IsNullOrEmpty(claims.Nickname))
            {
                w.WriteString("nickname", claims.Nickname);
            }

            if (wantRoles && claims.Roles is { Count: > 0 })
            {
                w.WriteStartArray("roles");
                foreach (var role in claims.Roles)
                {
                    w.WriteStringValue(role);
                }

                w.WriteEndArray();
            }
        });
        return Base64Url.EncodeToString(header) + "." + Base64Url.EncodeToString(body);
    }

    private static string AuditPayload(WagIssueRequest r, string jti, int keyVersion, string digest, DateTimeOffset exp, bool nickname, bool roles) =>
        Encoding.UTF8.GetString(Write(w =>
        {
            w.WriteString("spec", WagConstants.SpecRevision);
            w.WriteString("sub", WagConstants.SubjectPrefix + r.AgentId);
            w.WriteString("aud", r.Audience);
            if (r.Resource is not null)
            {
                w.WriteString("resource", r.Resource);
            }

            w.WriteString("jti", jti);
            w.WriteNumber("kid", keyVersion);
            w.WriteNumber("exp", exp.ToUnixTimeSeconds());
            w.WriteString("digest", digest);
            w.WriteBoolean("nickname", nickname);
            w.WriteBoolean("roles", roles);
        }));

    private static byte[] Write(Action<Utf8JsonWriter> body)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            body(writer);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }
}
