using Bazaar.UpdateFeed;

namespace Bazaar.ModuleRebuild;

/// <summary>
/// Builds the clients, then publishes the complete set to the update feed (doc 37 section 4e). A failed build is returned as it is and
/// nothing is published, so the previous feed stays; a failed publish fails the step with its reason.
/// </summary>
public sealed class PublishingClientRebuild(
    IClientRebuild inner,
    IUpdateFeedPublisher publisher,
    string setDirectory,
    string version,
    string channel) : IClientRebuild
{
    /// <inheritdoc />
    public async Task<ClientRebuildResult> RebuildAsync(RebuildRequest request, CancellationToken ct = default)
    {
        var built = await inner.RebuildAsync(request, ct).ConfigureAwait(false);
        if (!built.Succeeded)
        {
            return built;
        }

        var published = await publisher.PublishAsync(new UpdateFeedPublishRequest(setDirectory, version, channel), ct).ConfigureAwait(false);
        return published.Published
            ? new ClientRebuildResult(true, built.Summary + "; " + published.Summary)
            : new ClientRebuildResult(false, "clients built but not published: " + published.Summary);
    }
}
