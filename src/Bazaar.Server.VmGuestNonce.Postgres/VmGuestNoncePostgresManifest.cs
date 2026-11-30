namespace Bazaar.Server.VmGuestNonce.Postgres;

/// <summary>
/// The provider this project declares for the VmGuestNonce module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral <c>IGuestNonceStore</c> port and is composed by the host with <c>AddBazaarVmGuestNoncePostgres</c>.
/// </summary>
public static class VmGuestNoncePostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "vm-guest-nonce-postgres";
}
