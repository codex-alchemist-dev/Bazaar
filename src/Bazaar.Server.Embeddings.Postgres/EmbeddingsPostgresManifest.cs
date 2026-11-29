namespace Bazaar.Server.Embeddings.Postgres;

/// <summary>
/// The provider this project declares for its neutral module (module manifest rule, section F). It supplies the Postgres stores behind the
/// module's neutral ports and is composed by the host through its <c>Add…Postgres</c> registration.
/// </summary>
public static class EmbeddingsPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "embeddings-postgres";
}
