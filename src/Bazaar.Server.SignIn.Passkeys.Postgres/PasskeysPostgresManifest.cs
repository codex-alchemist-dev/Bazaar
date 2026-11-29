namespace Bazaar.Server.SignIn.Passkeys.Postgres;

/// <summary>
/// The provider this project declares for the Passkeys sign-in module (module manifest rule, section F). It supplies the
/// <c>passkey_credential</c> store behind the neutral Passkeys port and is composed by the host with <c>AddBazaarSignInPasskeysPostgres</c>.
/// </summary>
public static class PasskeysPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "sign-in-passkeys-postgres";
}
