using Bazaar.Server.Components.Remote;
using Bazaar.Server.Identity.Signing;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.Server.Remote.Wire;

/// <summary>
/// The production connection authenticator (doc 02 "Connection and handshake", doc 32 section 5): the credential is the access token that
/// sign-in or <c>POST /auth/refresh</c> issued. The same authenticator answers the wire socket and every guarded HTTP route, so a token
/// that works on one works on the other.
/// </summary>
/// <remarks>
/// The token proves a signature and an expiry. Revocation and removal are judged here against the device and human rows (immediate, doc 32
/// section 5), so a revoked device or a suspended person gets nothing. Every refusal is the same <see cref="AuthResult.Fail"/>; the reason
/// is for the server log only and the token is never logged. Anything unexpected (an unreachable key store, a failing lookup) refuses.
/// </remarks>
public sealed class AccessTokenConnectionAuthenticator(IAccessTokenSigner signer, SignedInPersonLookup people) : IConnectionAuthenticator
{
    private const string _bearerPrefix = "Bearer ";
    private const string _ownerRole = "owner";

    /// <summary>The principal kind for a person: <c>owner</c> for the instance owner, <c>human</c> for everyone else (<c>coworker</c>).</summary>
    internal static string KindOf(string role) => string.Equals(role, _ownerRole, StringComparison.Ordinal) ? "owner" : "human";

    public async ValueTask<AuthResult> AuthenticateAsync(HelloCredential? credential, DeviceInfo device, CancellationToken cancellationToken)
    {
        var token = TokenOf(credential);
        if (token is null) return AuthResult.Fail("no credential was presented");

        try
        {
            var claims = await signer.VerifyAsync(token, cancellationToken).ConfigureAwait(false);
            if (claims is null) return AuthResult.Fail("access token refused");

            var person = await people.FindAsync(claims.DeviceId, claims.HumanId, claims.DeviceRevision, cancellationToken).ConfigureAwait(false);
            if (person is null) return AuthResult.Fail("device revoked or person not active");

            return AuthResult.Success(
                new PrincipalRef(person.HumanId, KindOf(person.Role)),
                person.DeviceId.ToString("D"),
                claims.ExpiresAt);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // Fail closed: whatever went wrong, no connection is accepted.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return AuthResult.Fail("authentication unavailable: " + ex.GetType().Name);
        }
    }

    /// <summary>The token of a credential, with an optional case-insensitive "Bearer " prefix removed, or null when there is none.</summary>
    internal static string? TokenOf(HelloCredential? credential)
    {
        var value = credential?.Value;
        if (string.IsNullOrWhiteSpace(value)) return null;
        var token = value.StartsWith(_bearerPrefix, StringComparison.OrdinalIgnoreCase) ? value[_bearerPrefix.Length..].Trim() : value.Trim();
        return token.Length == 0 ? null : token;
    }
}
