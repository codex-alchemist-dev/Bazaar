namespace Bazaar.Server.Vault.Postgres;

/// <summary>
/// The provider this project declares for the Vault component (module manifest rule, section F). It supplies the Postgres stores
/// behind the component's store contracts and is composed by the host through its <c>Add…Postgres</c> registration.
/// </summary>
public static class VaultPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "vault-postgres";
}
