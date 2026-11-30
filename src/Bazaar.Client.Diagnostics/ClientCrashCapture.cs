using System.Globalization;
using System.Reflection;
using Cdax.Telemetry.Capture;
using Cdax.Telemetry.Consent;
using Cdax.Telemetry.Redaction;

namespace Bazaar.Client.Diagnostics;

/// <summary>What a head tells the capture composition (doc 43 section 4.2).</summary>
/// <param name="DataDir">The client data directory. The queue, the sentinel and the install id live under its <c>crash</c> folder.</param>
/// <param name="ClientKind">The head, for example <c>windows</c>, <c>linux</c> or <c>android</c>.</param>
/// <param name="Device">The device profile fields the capture does not read.</param>
/// <param name="Channel">The release channel written into reports.</param>
/// <param name="Consent">Reads the consent settings. Null uses <see cref="ConsentSettings.Default"/>, which is ask mode (doc 43 section 7.3).</param>
/// <param name="Time">The clock. Null uses <see cref="TimeProvider.System"/>.</param>
/// <param name="AppVersion">The client version string. Null reads the entry assembly's informational version.</param>
public sealed record ClientCrashOptions(
    string DataDir,
    string ClientKind,
    CrashDeviceProfile Device,
    string Channel = ClientCrashCapture.DefaultChannel,
    Func<ConsentSettings>? Consent = null,
    TimeProvider? Time = null,
    string? AppVersion = null);

/// <summary>
/// The capture composition every head starts (doc 43 section 4.2 and work package 6): the redactor, the capture, the local
/// report queue, the crash-on-last-run sentinel (section 7.5) and the unhandled-exception hooks. Redaction runs inside the
/// capture, so nothing reaches the queue unredacted. The shipped consent is ask mode: reports are queued locally and nothing
/// is sent, because this composition runs no uploader. Disposing it is a clean exit and removes the sentinel.
/// </summary>
public sealed class ClientCrashCapture : IDisposable
{
    /// <summary>The release channel a head reports unless it passes one (versioning: pre-release 0.x is Beta).</summary>
    public const string DefaultChannel = "Beta";

    /// <summary>The folder under the data directory that holds the queue, the sentinel and the install id.</summary>
    public const string FolderName = "crash";

    private const string _queueFolder = "queue";
    private const string _installIdFile = "install-id";

    private readonly CrashSentinel _sentinel;

    private ClientCrashCapture(CrashHooks hooks, CrashReportQueue queue, CrashReportContext context, CrashSentinel sentinel)
    {
        _sentinel = sentinel;
        Hooks = hooks;
        Queue = queue;
        Context = context;
    }

    /// <summary>The installed hooks. Use <see cref="CrashHooks.Report"/> to capture a handled failure that has an error code.</summary>
    public CrashHooks Hooks { get; }

    /// <summary>The local report queue the hooks write to.</summary>
    public CrashReportQueue Queue { get; }

    /// <summary>The install, client and device information written into every report.</summary>
    public CrashReportContext Context { get; }

    /// <summary>Builds the composition and installs the hooks.</summary>
    public static ClientCrashCapture Start(ClientCrashOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.DataDir);
        ArgumentNullException.ThrowIfNull(options.Device);

        var time = options.Time ?? TimeProvider.System;
        var consent = options.Consent ?? (() => ConsentSettings.Default);
        var folder = Path.Combine(options.DataDir, FolderName);
        var context = new CrashReportContext(LoadInstallId(folder), options.ClientKind, options.Channel, options.Device);

        var redactor = new Redactor();
        var clientInfo = new RuntimeClientInfoProvider(options.AppVersion ?? EntryVersion(), []);
        var capture = new ClientCapture(redactor, clientInfo);
        var settings = consent();
        var limits = CrashQueueLimits.Default with { MaxAge = TimeSpan.FromDays(Math.Clamp(settings.LocalQueueDays, 1, 30)) };
        var queue = new CrashReportQueue(Path.Combine(folder, _queueFolder), limits, time);
        var sentinel = new CrashSentinel(Path.Combine(folder, CrashSentinel.FileName), queue, redactor, clientInfo, context, consent, time);
        var hooks = new CrashHooks(capture, queue, consent, new RingBuffer<CaptureLogEntry>(Math.Clamp(settings.LogLines, 1, 500)), context, time, sentinel);
        hooks.Install();
        return new ClientCrashCapture(hooks, queue, context, sentinel);
    }

    /// <summary>A memory bucket for the device profile, so no exact amount leaves the device (doc 43 section 4.1).</summary>
    public static string RamBucket(long totalBytes)
    {
        var gib = totalBytes / (1024.0 * 1024 * 1024);
        return gib switch
        {
            < 2 => "<2 GiB",
            < 4 => "2-4 GiB",
            < 8 => "4-8 GiB",
            < 16 => "8-16 GiB",
            < 32 => "16-32 GiB",
            _ => ">=32 GiB",
        };
    }

    /// <summary>The memory bucket of this process's host, from the runtime's view of available memory.</summary>
    public static string CurrentRamBucket() => RamBucket(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);

    /// <summary>The current UI culture tag, or <c>und</c> when none is set.</summary>
    public static string CurrentLocale() =>
        CultureInfo.CurrentUICulture.Name is { Length: > 0 } name ? name : "und";

    /// <summary>
    /// Removes the sentinel while the app is not in use. A head whose process the OS ends without a clean exit (Android, once the
    /// app is in the background) calls this, so that a normal kill is not reported as a crash on the next run (doc 43 section 7.5).
    /// </summary>
    public void Disarm() => _sentinel.Disarm();

    /// <summary>Writes the sentinel again when the app is back in use. See <see cref="Disarm"/>.</summary>
    public void Arm() => _sentinel.Arm();

    /// <summary>Unsubscribes the hooks, writes anything parked, and removes the sentinel: a clean exit.</summary>
    public void Dispose()
    {
        Hooks.FlushPending();
        Hooks.Dispose();
    }

    private static string EntryVersion()
    {
        var info = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return string.IsNullOrWhiteSpace(info) ? "0.0.0" : info;
    }

    // A random identifier, not hardware-derived (doc 43 section 5.1). If the file cannot be read or written the id lives for this run only.
    private static Guid LoadInstallId(string folder)
    {
        var path = Path.Combine(folder, _installIdFile);
        try
        {
            if (File.Exists(path) && Guid.TryParse(File.ReadAllText(path).Trim(), out var existing) && existing != Guid.Empty)
            {
                return existing;
            }

            var created = Guid.CreateVersion7();
            Directory.CreateDirectory(folder);
            File.WriteAllText(path, created.ToString("D"));
            return created;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Guid.CreateVersion7();
        }
    }
}
