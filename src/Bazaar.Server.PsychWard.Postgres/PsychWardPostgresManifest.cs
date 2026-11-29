namespace Bazaar.Server.PsychWard.Postgres;

/// <summary>
/// The provider this project declares for the PsychWard module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral PsychWard port and is composed by the host with <c>AddBazaarPsychWardPostgres</c>.
/// </summary>
public static class PsychWardPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "psych-ward-postgres";
}
