namespace Bazaar.Server.Notifications;

/// <summary>
/// The ids of the push channels the host registers (docs/design/94-notifications-channel-registry.md). Doc 94 names no ids for
/// these channels, so the values are chosen here. The text is plain, so this project needs no reference to the notification library.
/// </summary>
public static class NotificationChannelIds
{
    /// <summary>The Firebase Cloud Messaging wake channel.</summary>
    public const string PushFcm = "push-fcm";

    /// <summary>The UnifiedPush wake channel.</summary>
    public const string PushUnifiedPush = "push-unifiedpush";
}
