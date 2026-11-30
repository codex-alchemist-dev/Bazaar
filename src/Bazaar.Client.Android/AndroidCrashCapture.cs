using Bazaar.Client.Diagnostics;
using Cdax.Telemetry.Consent;

namespace Bazaar.Client.Android;

/// <summary>
/// Starts crash and error capture for the Android head (doc 43 sections 4.2 and 7.4). The capture, redaction, queue and
/// sentinel come from <c>Bazaar.Client.Diagnostics</c>; this head supplies the data directory and the device class.
/// </summary>
internal static class AndroidCrashCapture
{
    /// <summary>The <c>client.kind</c> this head writes into reports.</summary>
    internal const string ClientKind = "android";

    /// <summary>
    /// Installs the managed unhandled-exception hooks and the crash-on-last-run sentinel. Consent is ask mode unless the caller
    /// passes a reader (doc 43 section 7.3): reports are redacted and queued locally, and nothing is sent. The caller also
    /// routes the Android runtime's unhandled-exception event to <see cref="CrashHooks.Report"/>.
    /// </summary>
    internal static ClientCrashCapture Start(string dataDir, Func<ConsentSettings>? consent = null, TimeProvider? time = null) =>
        ClientCrashCapture.Start(new ClientCrashOptions(
            dataDir,
            ClientKind,
            new CrashDeviceProfile(ClientKind, ClientCrashCapture.CurrentRamBucket(), 1.0, "phone", "open", ClientCrashCapture.CurrentLocale()),
            Consent: consent,
            Time: time));
}
