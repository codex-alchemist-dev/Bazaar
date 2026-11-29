namespace Bazaar.Server.SignIn.WebAuthn.Postgres;

/// <summary>
/// The provider this project declares for the WebAuthn sign-in module (module manifest rule, section F). It supplies the
/// <c>webauthn_credential</c> store and is composed by the host with <c>AddBazaarSignInWebAuthnPostgres</c>.
/// </summary>
public static class WebAuthnPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "sign-in-webauthn-postgres";
}
