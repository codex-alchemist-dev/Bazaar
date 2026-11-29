namespace Bazaar.Server.Interrupts.Postgres;

/// <summary>
/// The provider this project declares for the Interrupts module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral Interrupts port and is composed by the host with <c>AddBazaarInterruptsPostgres</c>.
/// </summary>
public static class InterruptsPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "interrupts-postgres";
}
