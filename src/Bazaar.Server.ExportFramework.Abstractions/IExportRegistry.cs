namespace Bazaar.Server.ExportFramework;

/// <summary>The registry of export providers (doc 76 section 5.3). Every enabled provider module is in it; the caller names the id.</summary>
public interface IExportRegistry
{
    /// <summary>The registered providers, ordered by id.</summary>
    IReadOnlyList<ExportProviderInfo> List();

    /// <summary>
    /// Runs one provider. Never throws for a bad request, an unknown provider, a refusal or a failing provider: each is an
    /// <see cref="ExportResult"/> with an error code. Only cancellation of <paramref name="ct"/> propagates.
    /// </summary>
    ValueTask<ExportResult> RunAsync(ExportRequest request, CancellationToken ct);
}
