using Bazaar.Wire.Abstractions;

namespace Bazaar.Server.Wire.Connection;

/// <summary>
/// Lets a transport module check a credential with the server's <see cref="IConnectionAuthenticator"/> without referencing it
/// (doc 90 section 9): the principal travels back as <see cref="TransportPrincipal"/> text.
/// </summary>
internal sealed class ConnectionAuthenticatorAdapter(IConnectionAuthenticator authenticator) : IWireTransportAuthenticator
{
    public async ValueTask<WireAuthResult> AuthenticateAsync(string? credential, string transport, string? deviceId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(credential)) return WireAuthResult.Fail("no credential");
        var result = await authenticator.AuthenticateAsync(
            new HelloCredential(credential), new DeviceInfo(deviceId ?? string.Empty, string.Empty, string.Empty), cancellationToken).ConfigureAwait(false);
        return result.Ok && result.Principal is not null
            ? WireAuthResult.Success(TransportPrincipal.Format(result.Principal), result.DeviceId, result.ExpiresAt)
            : WireAuthResult.Fail(result.Reason ?? "refused");
    }
}
