namespace Bazaar.Erasure.Postgres;

/// <summary>
/// The provider this project declares for the Erasure module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral Erasure port and is composed by the host with <c>AddBazaarErasurePostgres</c>.
/// </summary>
public static class ErasurePostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "erasure-postgres";
}
