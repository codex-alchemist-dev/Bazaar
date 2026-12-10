using Bazaar.Server.Components.Remote;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.SignIn.WebAuthn.Registration;
using Cdax.Identity.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SignIn.WebAuthn.Session;

/// <summary>
/// Names the person already signed in on a passkey registration request (the WebAuthn <c>IRegistrationPrincipalResolver</c> port) (<c>/signin/register/begin</c> and <c>/signin/register</c>), so
/// they can enrol another passkey. The person is the bearer access token's, and the token must verify and its device and person must
/// both still be active (the same test as <c>GET /auth/whoami</c>). A missing header, verifier or lookup resolves nobody.
/// </summary>
public sealed class HostEnrolmentCaller(IServiceProvider services) : IRegistrationPrincipalResolver
{
    private const string _bearer = "Bearer ";

    /// <inheritdoc />
    public async Task<Guid?> ResolveAsync(HttpContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith(_bearer, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var verifier = services.GetService<IAccessTokenVerifier>();
        var lookup = services.GetService<SignedInPersonLookup>();
        var token = header[_bearer.Length..].Trim();
        if (verifier is null || lookup is null || !verifier.TryVerify(token, out var caller))
        {
            return null;
        }

        var person = await lookup.FindAsync(caller.DeviceId, caller.HumanId, caller.DeviceRevision, ct).ConfigureAwait(false);
        return person?.HumanId;
    }
}
