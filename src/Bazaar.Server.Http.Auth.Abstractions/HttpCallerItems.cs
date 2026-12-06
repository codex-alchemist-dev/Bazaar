using Microsoft.AspNetCore.Http;

namespace Bazaar.Server.Http.Auth;

/// <summary>
/// What the caller authenticator leaves on <see cref="HttpContext.Items"/> beyond the principal. The device id is the one the
/// authenticated credential is bound to (<c>AuthResult.DeviceId</c>); it is absent when the credential carries no device binding.
/// </summary>
public static class HttpCallerItems
{
    /// <summary>The <see cref="HttpContext.Items"/> key of the bound device id (a string).</summary>
    public const string DeviceIdKey = "bazaar.caller.device_id";

    /// <summary>The device id the caller's credential is bound to, or null when it has none.</summary>
    public static string? BoundDeviceId(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        return http.Items.TryGetValue(DeviceIdKey, out var value) && value is string { Length: > 0 } id ? id : null;
    }
}
