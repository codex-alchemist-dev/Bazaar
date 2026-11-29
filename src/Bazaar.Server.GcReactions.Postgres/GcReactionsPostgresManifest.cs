namespace Bazaar.Server.GcReactions.Postgres;

/// <summary>
/// The provider this project declares for its neutral module (module manifest rule, section F). It supplies the Postgres store
/// behind the module's neutral port and is composed by the host through its <c>Add…Postgres</c> registration.
/// </summary>
public static class GcReactionsPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "gc-reactions-postgres";
}
