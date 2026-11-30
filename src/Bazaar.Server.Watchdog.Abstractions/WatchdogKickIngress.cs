using System.Net;

namespace Bazaar.Server.Watchdog;

/// <summary>An out-of-process kick as the loopback endpoint receives it (doc 75 section 5.2). The token never travels on a command line.</summary>
public sealed record KickRequest(string ServiceId, string InstanceId, string Version, string? Token, IPAddress? RemoteAddress);

/// <summary>What happened to a <see cref="KickRequest"/>.</summary>
public enum KickOutcome
{
    /// <summary>Recorded.</summary>
    Accepted,

    /// <summary>A field was empty, too long or carried a control character.</summary>
    Invalid,

    /// <summary>The caller was not on loopback. A floor, not a setting.</summary>
    NotLoopback,

    /// <summary>The token is missing, or is not scoped to this (service, instance).</summary>
    Unauthorized,

    /// <summary>No descriptor is registered for the service.</summary>
    UnknownService,
}

/// <summary>
/// The port a transport adapter (HTTP on the loopback wire surface, doc 02; transport is doc 75 open question Q3) calls for each
/// out-of-process kick.
/// </summary>
public interface IKickIngress
{
    /// <summary>Checks the request and, when allowed, kicks. Never throws for a bad request.</summary>
    KickOutcome Submit(KickRequest request);
}

/// <summary>
/// Checks a per-instance kick token. The Identity-minted implementation is a later work package (doc 75 WP5); until one is
/// registered the default denies every token (fail closed).
/// </summary>
public interface IKickTokenValidator
{
    /// <summary>True when <paramref name="token"/> is valid for exactly this service and instance.</summary>
    bool IsValid(string token, string serviceId, string instanceId);
}
