using Android.App;
using Android.Content;
using Bazaar.Client.Push;

namespace Bazaar.Client.Android.Push;

/// <summary>
/// Shows the local notification for a wake that found something new (doc 29 Background delivery). The lock screen text is fixed
/// per wake kind and never carries fetched content, so nothing private shows on a locked phone (<see cref="ILocalNotifier"/>).
/// Needs POST_NOTIFICATIONS; without it Android drops the notification and the next foreground start shows the content.
/// UNVERIFIED on device.
/// </summary>
public sealed class AndroidLocalNotifier(Context context) : ILocalNotifier
{
    private const string ChannelId = "bazaar.wake";

    /// <inheritdoc />
    public Task ShowAsync(WakeKind kind, CancellationToken ct)
    {
        var manager = (NotificationManager?)context.GetSystemService(Context.NotificationService);
        if (manager is null)
        {
            return Task.CompletedTask;
        }

        manager.CreateNotificationChannel(new NotificationChannel(ChannelId, "Bazaar", NotificationImportance.Default));
        var open = PendingIntent.GetActivity(
            context, 0, new Intent(context, typeof(MainActivity)).AddFlags(ActivityFlags.SingleTop), PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        var notification = new Notification.Builder(context, ChannelId)
            .SetContentTitle("Bazaar")!
            .SetContentText(TextFor(kind))!
            .SetSmallIcon(global::Android.Resource.Drawable.IcDialogInfo)!
            .SetContentIntent(open)!
            .SetAutoCancel(true)!
            .SetVisibility(NotificationVisibility.Private)!
            .Build()!;
        manager.Notify(((int)kind) + 1, notification);
        return Task.CompletedTask;
    }

    /// <summary>The fixed text for a wake kind. Public so a test of the head can check that no content is used.</summary>
    public static string TextFor(WakeKind kind) => kind switch
    {
        WakeKind.Mention => "You were mentioned.",
        WakeKind.DirectMessage => "You have a direct message.",
        WakeKind.OwnerDecision => "A decision is waiting for you.",
        WakeKind.Quota => "A usage limit is close.",
        _ => "Something new is waiting.",
    };
}
