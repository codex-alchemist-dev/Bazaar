namespace Bazaar.Server.ReaderSessions.Postgres;

/// <summary>
/// The provider this project declares for the ReaderSessions module (module manifest rule, section F). It supplies the Postgres
/// hand-over rows and reader scratch behind the neutral ports and is composed by the host with <c>AddBazaarReaderSessionsPostgres</c>.
/// </summary>
public static class ReaderSessionsPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "reader-sessions-postgres";
}
