namespace Bazaar.Server.Settings.Postgres;

/// <summary>
/// The provider this project declares for the settings feature (module manifest rule, section F). It supplies the Postgres
/// <c>ISettingStore</c> and is composed by the host through its <c>Add…Postgres</c> registration.
/// </summary>
public static class SettingsPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "settings-postgres";
}
