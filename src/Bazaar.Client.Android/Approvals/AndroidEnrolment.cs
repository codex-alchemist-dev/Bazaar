using Android.App;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.DeviceEnrolment;
using Bazaar.Client.OwnerId.Avalonia;
using Bazaar.Client.SignIn;

namespace Bazaar.Client.Android.Approvals;

/// <summary>Builds the phone's enrolment card (doc 32 section 5b, doc 29 Approvals): the hardware key, the platform credential, the console-code starter and the preferences that approval gates are built from on the next start.</summary>
public static class AndroidEnrolment
{
    /// <summary>The device class on the wire for this head (doc 32 section 5b).</summary>
    public const string DeviceClass = "android";

    /// <summary>
    /// The card's model. <paramref name="alreadyEnrolled"/> is true when the preferences already name an approval device, so the card
    /// shows the enrolled state instead of a form. The relying party id is the server's host name.
    /// </summary>
    public static EnrolDeviceViewModel Create(ServerEndpoint endpoint, Func<Activity?> activity, ISessionStore sessions, bool alreadyEnrolled)
    {
        var store = new AndroidApprovalDeviceStore(activity);
        var starter = new TypedConsoleCodeStarter();
        var client = new SessionEnrolmentClient(
            endpoint.CreateHttpClient,
            sessions,
            new HttpWhoAmIClient(endpoint.CreateHttpClient()),
            DeviceClass,
            new AndroidApprovalKeyProvisioner(),
            new AndroidPlatformCredentialCreator(activity, endpoint.BaseAddress.Host),
            starter,
            KeystoreDeviceApprovalSigner.KeyAlias,
            store);
        return new EnrolDeviceViewModel(client, starter, alreadyEnrolled);
    }
}
