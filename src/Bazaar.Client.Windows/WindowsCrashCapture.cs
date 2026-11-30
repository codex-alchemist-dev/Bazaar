using Bazaar.Client.Diagnostics;
using Cdax.Telemetry.Consent;

namespace Bazaar.Client.Windows;

/// <summary>
/// Starts crash and error capture for the Windows head (doc 43 section 4.2). The head owns where the data lives and which
/// device class it reports; the capture, redaction, queue and sentinel come from <c>Bazaar.Client.Diagnostics</c>.
/// </summary>
internal static class WindowsCrashCapture
{
    /// <summary>The <c>client.kind</c> this head writes into reports.</summary>
    internal const string ClientKind = "windows";

    /// <summary>
    /// Installs the unhandled-exception hooks and the crash-on-last-run sentinel. Consent is ask mode unless the caller passes
    /// a reader (doc 43 section 7.3): reports are redacted and queued locally, and nothing is sent. Dispose on a clean exit.
    /// </summary>
    internal static ClientCrashCapture Start(string dataDir, Func<ConsentSettings>? consent = null, TimeProvider? time = null) =>
        ClientCrashCapture.Start(new ClientCrashOptions(
            dataDir,
            ClientKind,
            new CrashDeviceProfile(ClientKind, ClientCrashCapture.CurrentRamBucket(), 1.0, "desktop", "open", ClientCrashCapture.CurrentLocale()),
            Consent: consent,
            Time: time));
}
