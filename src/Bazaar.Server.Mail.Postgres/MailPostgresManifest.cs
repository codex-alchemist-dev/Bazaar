namespace Bazaar.Server.Mail.Postgres;

/// <summary>
/// The provider this project declares for its neutral module (module manifest rule, section F). It supplies the Postgres
/// quarantine store behind the mail module's <c>IMailQuarantineStore</c> and is composed by the host through its
/// <c>AddBazaarMailPostgres</c> registration.
/// </summary>
public static class MailPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "mail-postgres";
}
