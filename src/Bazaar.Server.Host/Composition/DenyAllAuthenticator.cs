using Bazaar.Server.Wire.Connection;

namespace Bazaar.Server.Host.Composition;

/// <summary>Fail-closed fallback that refuses every credential. Used only when the remote wire part is not composed, so no unauthenticated connection can ever be accepted.</summary>
public sealed class DenyAllAuthenticator : IConnectionAuthenticator
{
    public ValueTask<AuthResult> AuthenticateAsync(HelloCredential? credential, DeviceInfo device, CancellationToken cancellationToken) =>
        ValueTask.FromResult(AuthResult.Fail("no authenticator is configured"));
}
