namespace Bazaar.Server.SignIn.WebAuthn.Session;

/// <summary>The provider this project declares for the sign-in WebAuthn module (module manifest rule, section F): the signed-in session behind "add another passkey".</summary>
public static class SessionManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "sign-in-webauthn-session";
}
