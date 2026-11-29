using Bazaar.Server.Wire.Connection;

namespace Bazaar.Server.Blobs.Http.Tests;

/// <summary>Credentials are looked up in a table, so the blob routes can be tested without an identity service.</summary>
public sealed class FakeAuthenticator : IConnectionAuthenticator
{
    private readonly Dictionary<string, AuthResult> _known = new(StringComparer.Ordinal);

    /// <summary>Accepts <paramref name="credential"/> as <paramref name="principal"/>.</summary>
    public FakeAuthenticator Allow(string credential, PrincipalRef principal)
    {
        _known[credential] = AuthResult.Success(principal);
        return this;
    }

    /// <inheritdoc />
    public ValueTask<AuthResult> AuthenticateAsync(HelloCredential? credential, DeviceInfo device, CancellationToken cancellationToken) =>
        ValueTask.FromResult(
            credential is not null && _known.TryGetValue(credential.Value, out var result) ? result : AuthResult.Fail("unknown credential"));
}
