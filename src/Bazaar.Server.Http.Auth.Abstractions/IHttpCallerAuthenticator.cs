using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Http;

namespace Bazaar.Server.Http.Auth;

/// <summary>
/// The caller-authentication port of the authenticated HTTP surface (doc 02 WP10, doc 15). One implementation (<c>Bazaar.Server.Http.Auth</c>)
/// runs the transport check (403), the bearer token (401), expiry (401) and the HTTP rate bucket (429). Modules never implement it; they
/// guard their routes through <see cref="HttpCallerGuard"/>, which fails closed (503) when no implementation is registered.
/// </summary>
public interface IHttpCallerAuthenticator
{
    /// <summary>The principal, or the answer to send. Exactly one of the two is set.</summary>
    Task<(PrincipalRef? Principal, IResult? Failure)> AuthenticateAsync(HttpContext http);
}
