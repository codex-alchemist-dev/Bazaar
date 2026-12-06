namespace Bazaar.Server.Kodo;

/// <summary>
/// One device registration of the owner that can be woken: the id of the wake channel that reaches it (the Notifications registry id of
/// the FCM or UnifiedPush sender) and the provider's registration token. The token is a secret: never logged, never put in an alert.
/// </summary>
/// <param name="ChannelId">The wake channel id registered in the Notifications channel registry.</param>
/// <param name="Token">The provider registration token for the device.</param>
public sealed record OwnerWakeTarget(string ChannelId, string Token);

/// <summary>
/// Where Kodo's push alerts go (docs/design/94-notifications-channel-registry.md, "Alert delivery recipient" [PROPOSED]): the owner's
/// device registrations, read from the owner's notification settings and the push registrations the Notifications module keeps. Kodo
/// owns only this port. The Notifications module implements it; with no implementation Kodo sends no push alert.
/// </summary>
public interface IOwnerWakeTargets
{
    /// <summary>The owner's wakeable devices now. Empty when the owner has none or has switched push alerts off.</summary>
    ValueTask<IReadOnlyList<OwnerWakeTarget>> ListAsync(CancellationToken cancellationToken);
}
