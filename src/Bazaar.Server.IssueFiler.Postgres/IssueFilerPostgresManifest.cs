namespace Bazaar.Server.IssueFiler.Postgres;

/// <summary>
/// The provider this project declares for the Issue Filer module (module manifest rule, section F). It supplies the Postgres ledger
/// behind <see cref="IIssueLedgerWriter"/> and <see cref="IIssueLedgerReader"/>.
/// </summary>
public static class IssueFilerPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "issue-filer-postgres";
}
