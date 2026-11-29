namespace Bazaar.Server.AuditReader.Postgres;

/// <summary>
/// The provider this project declares for the AuditReader module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral AuditReader port and is composed by the host with <c>AddBazaarAuditReaderPostgres</c>.
/// </summary>
public static class AuditReaderPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "audit-reader-postgres";
}
