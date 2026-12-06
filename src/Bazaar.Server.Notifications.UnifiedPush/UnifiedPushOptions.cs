namespace Bazaar.Server.Notifications.UnifiedPush;

/// <summary>
/// Operator options for the UnifiedPush wake channel. Endpoints must use https. Plain http endpoints are refused unless the
/// operator sets <see cref="AllowHttp"/>, for example for a self-hosted distributor on a trusted network.
/// </summary>
/// <param name="AllowHttp">True to accept http endpoints as well as https. Defaults to false. No configuration key is defined for it yet (doc 94 is silent).</param>
public sealed record UnifiedPushOptions(bool AllowHttp = false);
