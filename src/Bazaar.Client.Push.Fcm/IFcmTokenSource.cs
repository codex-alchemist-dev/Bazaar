namespace Bazaar.Client.Push.Fcm;

/// <summary>
/// The device's FCM registration token source. The Android head implements it with the Firebase Messaging SDK. A token change
/// must re-register the device with the server (doc 29, Background delivery).
/// </summary>
public interface IFcmTokenSource
{
    /// <summary>Returns the current FCM registration token for this device.</summary>
    Task<string> GetRegistrationTokenAsync(CancellationToken ct);
}
