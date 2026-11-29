namespace Bazaar.Server.SchemaIdentity.Postgres;

/// <summary>
/// The provider this project declares for the SchemaIdentity module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral SchemaIdentity port and is composed by the host with <c>AddBazaarSchemaIdentityPostgres</c>.
/// </summary>
public static class SchemaIdentityPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "schema-identity-postgres";
}
