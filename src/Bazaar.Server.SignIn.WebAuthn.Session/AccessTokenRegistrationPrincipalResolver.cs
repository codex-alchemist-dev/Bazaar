using Bazaar.Server.Components.Remote;
using Bazaar.Server.Identity.Signing;
using Bazaar.Server.SignIn.WebAuthn.Registration;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.SignIn.WebAuthn.Session;

/// <summary>
/// Names the signed-in person on a registration request from the session access token (doc 32 section 4: a signed-in human adds another
/// passkey). Signature, expiry, a live device and an active person must all hold; every other case resolves nobody, so the caller falls
/// back to the bootstrap code or is refused. The token is never logged.
/// </summary>
public sealed class AccessTokenRegistrationPrincipalResolver(IAccessTokenSigner signer, SignedInPersonLookup people) : IRegistrationPrincipalResolver
{
    private const string _bearer = "Bearer ";

    public async Task<Guid?> ResolveAsync(HttpContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith(_bearer, StringComparison.OrdinalIgnoreCase)) return null;
        var token = header[_bearer.Length..].Trim();
        if (token.Length == 0) return null;

        try
        {
            var claims = await signer.VerifyAsync(token, ct).ConfigureAwait(false);
            if (claims is null) return null;
            var person = await people.FindAsync(claims.DeviceId, claims.HumanId, claims.DeviceRevision, ct).ConfigureAwait(false);
            return person?.HumanId;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // Fail closed: any error resolves nobody.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }
}

/// <summary>The person store's view of a principal: it must exist and be active, so a passkey is never enrolled for a principal that cannot get a device.</summary>
public sealed class PersonStoreRegistrationPrincipalDirectory(IRefreshCredentialStore store) : IRegistrationPrincipalDirectory
{
    public async Task<bool> IsActivePersonAsync(Guid principalId, CancellationToken ct = default) =>
        await store.FindHumanAsync(principalId, ct).ConfigureAwait(false) is { Status: "active" };
}

public static class SessionServiceCollectionExtensions
{
    /// <summary>
    /// Registers the host's enrolment caller as the "who is signed in" resolver, until <see cref="AddBazaarSignInWebAuthnSession"/> replaces it
    /// with the signer-backed one. Unlike a missing registration, it resolves nobody when the verifier or lookup is absent.
    /// </summary>
    public static IServiceCollection AddBazaarSignInHostEnrolment(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IRegistrationPrincipalResolver, HostEnrolmentCaller>();
        return services;
    }

    /// <summary>Replaces the "nobody is signed in" resolver with the access-token one. Needs the signer and <see cref="SignedInPersonLookup"/>.</summary>
    public static IServiceCollection AddBazaarSignInWebAuthnSession(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.RemoveAll<IRegistrationPrincipalResolver>();
        services.AddSingleton<IRegistrationPrincipalResolver, AccessTokenRegistrationPrincipalResolver>();
        services.RemoveAll<IRegistrationPrincipalDirectory>();
        services.AddSingleton<IRegistrationPrincipalDirectory, PersonStoreRegistrationPrincipalDirectory>();
        return services;
    }
}
