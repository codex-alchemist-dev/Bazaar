namespace Bazaar.Server.TalentPool.Postgres;

/// <summary>
/// The provider this project declares for its neutral module (module manifest rule, section F). It supplies the Postgres stores behind
/// the Talent Pool's ports and is composed by the host through its <c>AddBazaarTalentPoolPostgres</c> registration.
/// </summary>
public static class TalentPoolPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "talent-pool-postgres";
}
