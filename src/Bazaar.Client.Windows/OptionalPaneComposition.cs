using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.HardwareProbe;
using Bazaar.Client.HardwareProbe.Http;
using Bazaar.Client.IssueFiler;
using Bazaar.Client.IssueFiler.Http;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Reimport;
using Bazaar.Client.Reimport.Http;
using Bazaar.Client.SleepWake;
using Bazaar.Client.SleepWake.Http;
using Bazaar.Client.StatusIncidents;
using Bazaar.Client.StatusIncidents.Http;
using Bazaar.Client.Support;
using Bazaar.Client.Support.Http;
using Bazaar.Client.Watchdog;
using Bazaar.Client.Watchdog.Http;

namespace Bazaar.Client.Windows;

/// <summary>
/// Hands the optional pane modules (docs 74 to 77: Support, StatusIncidents, Reimport, IssueFiler (doc 70), HardwareProbe, Watchdog, SleepWake) the server
/// links they read, through <see cref="PaneModuleContext.With{T}"/>. The modules are EnabledByDefault false, so nothing here opens a tab;
/// the links only make an enabled pane connect instead of saying it is not connected.
/// </summary>
internal static class OptionalPaneComposition
{
    /// <summary>
    /// Adds the HTTP adapters bound to <paramref name="endpoint"/>. The hardware probe also needs a device id and a tier cache, which live
    /// under <paramref name="stateDirectory"/>; the probe only runs when the Hardware pane asks.
    /// </summary>
    public static PaneModuleContext WithOptionalPanes(this PaneModuleContext context, ServerEndpoint endpoint, string stateDirectory, string clientBuild)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentException.ThrowIfNullOrEmpty(stateDirectory);
        var support = HttpSupportClient.Create(endpoint);
        return context
            .With<ISupportPort>(support)
            .With<IOpenIncidentSource>(support)
            .With<IStatusIncidentsPort>(HttpStatusIncidentsClient.Create(endpoint))
            .With<IReimportPort>(HttpReimportClient.Create(endpoint))
            .With<IIssueFilerPort>(HttpIssueFilerClient.Create(endpoint))
            .With<IWatchdogFeed>(HttpWatchdogFeed.Create(endpoint))
            .With<ISleepWakeFeed>(HttpSleepWakeFeed.Create(endpoint))
            .With(Probe(endpoint, stateDirectory, clientBuild));
    }

    private static ClientHardwareProbe Probe(ServerEndpoint endpoint, string stateDirectory, string clientBuild) =>
        new(
            [new RuntimeFacetProvider()],
            HttpHardwareProfileUploader.Create(endpoint),
            new ClientTierSource(new FileTierCache(Path.Combine(stateDirectory, "hardware-tier.json"))),
            DeviceId(Path.Combine(stateDirectory, "hardware-device-id")),
            "desktop",
            clientBuild);

    // A random id kept next to the tier cache: never a serial or a hostname (doc 74 section 5.1).
    private static string DeviceId(string path)
    {
        try
        {
            if (File.Exists(path) && File.ReadAllText(path).Trim() is { Length: > 0 } stored)
            {
                return stored;
            }

            var created = "client-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, created);
            return created;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unwritable state folder: an id for this run only, so the probe still works.
            return "client-" + Guid.NewGuid().ToString("N");
        }
    }
}
