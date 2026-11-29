namespace Bazaar.Server.CompanyMemory.Postgres;

/// <summary>
/// The provider this project declares for its neutral module (module manifest rule, section F). It supplies the Postgres store
/// behind the module's neutral port and is composed by the host through its <c>Add…Postgres</c> registration.
/// </summary>
public static class CompanyMemoryPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "company-memory-postgres";
}
