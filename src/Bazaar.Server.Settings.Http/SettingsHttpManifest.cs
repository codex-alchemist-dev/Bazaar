namespace Bazaar.Server.Settings.Http;

/// <summary>
/// The part this project declares for the settings feature (module manifest rule, section F): the <c>GET /settings</c> list and the <c>PUT /settings/{key}</c> write
/// route. It shares the feature's Abstractions project and is composed by the host through <c>MapBazaarSettingsRoutes</c>.
/// </summary>
public static class SettingsHttpManifest
{
    /// <summary>Stable id of this part.</summary>
    public const string PartId = "settings-http";
}
