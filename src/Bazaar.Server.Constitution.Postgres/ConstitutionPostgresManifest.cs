namespace Bazaar.Server.Constitution.Postgres;

/// <summary>
/// The provider this project declares for its neutral module (module manifest rule, section F). It supplies the Postgres store behind
/// the module's acknowledgement port and is composed by the host through its <c>Add…Postgres</c> registration.
/// </summary>
public static class ConstitutionPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "constitution-postgres";
}
