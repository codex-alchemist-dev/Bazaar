using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using Bazaar.Client.Diagnostics;
using Bazaar.Client.Fonts;

namespace Bazaar.Client.Android;

[Application(NetworkSecurityConfig = "@xml/network_security_config")]
public class BazaarAndroidApplication : AvaloniaAndroidApplication<App>
{
    public BazaarAndroidApplication(nint javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
    }

    /// <summary>The crash capture (doc 43 section 4.2), or null before <see cref="OnCreate"/>. It lives as long as the process.</summary>
    internal static ClientCrashCapture? CrashCapture { get; private set; }

    public override void OnCreate()
    {
        base.OnCreate();
        // Capture starts before the first activity. The shipped consent is ask: reports are redacted and queued locally, nothing is sent (section 7.3).
        var directory = Context?.FilesDir?.AbsolutePath ?? Path.GetTempPath();
        var capture = AndroidCrashCapture.Start(directory);
        CrashCapture = capture;
        // Exceptions that pass through the Android runtime bridge are not always seen by the app domain event, so route them to the same hooks.
        AndroidEnvironment.UnhandledExceptionRaiser += (_, args) => capture.Hooks.Report(args.Exception);
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) => base.CustomizeAppBuilder(builder).WithBazaarFonts();
}
