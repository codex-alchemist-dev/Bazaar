using System.Net;

namespace Bazaar.Server.Watchdog;

/// <summary>
/// The out-of-process kick check (doc 75 section 5.2 and 8): loopback callers only (a floor), well-formed ids, a token scoped to
/// exactly this (service, instance), and a registered service. A forged kick can only make a service look alive; Kodo's pull probe
/// is the independent check. The transport that calls this is a later package.
/// </summary>
public sealed class KickIngress(IWatchdogClient client, WatchdogRegistry registry, IKickTokenValidator tokens) : IKickIngress
{
    private const int _maxField = 128;

    /// <inheritdoc />
    public KickOutcome Submit(KickRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RemoteAddress is not { } remote || !IPAddress.IsLoopback(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote))
        {
            return KickOutcome.NotLoopback;
        }

        if (!Clean(request.ServiceId) || !Clean(request.InstanceId) || !Clean(request.Version))
        {
            return KickOutcome.Invalid;
        }

        if (string.IsNullOrEmpty(request.Token) || !tokens.IsValid(request.Token, request.ServiceId, request.InstanceId))
        {
            return KickOutcome.Unauthorized;
        }

        if (!registry.TryGetService(request.ServiceId, out _))
        {
            return KickOutcome.UnknownService;
        }

        client.Kick(request.ServiceId, request.InstanceId, request.Version);
        return KickOutcome.Accepted;
    }

    private static bool Clean(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= _maxField && !value.Any(char.IsControl);
}

/// <summary>The default token validator: denies every token, so out-of-process kicks fail closed until Identity-minted tokens are wired (doc 75 WP5).</summary>
public sealed class DenyAllKickTokenValidator : IKickTokenValidator
{
    /// <inheritdoc />
    public bool IsValid(string token, string serviceId, string instanceId) => false;
}
