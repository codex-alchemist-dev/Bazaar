using Android.App;
using Android.Content;
using Bazaar.Client.Push;
using Bazaar.Client.Push.UnifiedPush;

namespace Bazaar.Client.Android.Push;

/// <summary>
/// Receives the UnifiedPush connector broadcasts (doc 29 Background delivery) with no SDK: <c>NEW_ENDPOINT</c> stores the
/// distributor's endpoint (the wake address the server stores) and <c>MESSAGE</c> is a bare wake. Only the wake kind token is read
/// from the payload; every other field is dropped (<see cref="IBareWakeHandler"/>). The action names follow the UnifiedPush
/// connector protocol and are UNVERIFIED against a real distributor (owner test list). The FCM provider is not built here: it
/// needs the Firebase package and the operator's <c>google-services.json</c>.
/// </summary>
[BroadcastReceiver(Exported = true, Enabled = true)]
[IntentFilter(["org.unifiedpush.android.connector.NEW_ENDPOINT", "org.unifiedpush.android.connector.MESSAGE", "org.unifiedpush.android.connector.UNREGISTERED"])]
public sealed class UnifiedPushReceiver : BroadcastReceiver
{
    private const string Prefs = "bazaar";
    private const string EndpointKey = "unifiedpush_endpoint";

    /// <summary>Set by the app once the wake handler exists. Null before that, and a wake then does nothing.</summary>
    public static IBareWakeHandler? Handler { get; set; }

    /// <summary>Raised when the distributor issued a new endpoint, so the app can register it again.</summary>
    public static event Action? EndpointChanged;

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || intent?.Action is not { } action)
        {
            return;
        }

        var prefs = context.GetSharedPreferences(Prefs, FileCreationMode.Private);
        switch (action)
        {
            case "org.unifiedpush.android.connector.NEW_ENDPOINT":
                var endpoint = intent.GetStringExtra("endpoint");
                if (!string.IsNullOrWhiteSpace(endpoint))
                {
                    prefs?.Edit()?.PutString(EndpointKey, endpoint)?.Apply();
                    EndpointChanged?.Invoke();
                }

                break;
            case "org.unifiedpush.android.connector.UNREGISTERED":
                prefs?.Edit()?.Remove(EndpointKey)?.Apply();
                break;
            case "org.unifiedpush.android.connector.MESSAGE":
                var pending = GoAsync();
                var raw = intent.GetByteArrayExtra("message") is { } bytes ? System.Text.Encoding.UTF8.GetString(bytes) : null;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        if (Handler is { } handler)
                        {
                            await handler.HandleAsync(raw?.Trim(), CancellationToken.None).ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        pending?.Finish();
                    }
                });
                break;
        }
    }

    /// <summary>The stored endpoint, for <see cref="UnifiedPushPushProvider"/>.</summary>
    public static IUnifiedPushDistributor Distributor(Context context) => new StoredDistributor(context);

    private sealed class StoredDistributor(Context context) : IUnifiedPushDistributor
    {
        public Task<string?> GetEndpointAsync(CancellationToken ct) =>
            Task.FromResult(context.GetSharedPreferences(Prefs, FileCreationMode.Private)?.GetString(EndpointKey, null));
    }
}
