using Bazaar.Contracts.GitHub;
using PrRef = Bazaar.Server.GitHub.Adapter.PrRef;

namespace Bazaar.Server.GitHub.Wire;

/// <summary>The read model of a host with no database: it knows no PR, so the wire lists nothing and answers not_found.</summary>
public sealed class EmptyGitHubPrReadModel : IGitHubPrReadModel
{
    /// <inheritdoc />
    public Task<PrRef?> ResolveAsync(string prId, CancellationToken cancellationToken) => Task.FromResult<PrRef?>(null);

    /// <inheritdoc />
    public Task<PrListReply> ListAsync(PrListRequest request, CancellationToken cancellationToken) => Task.FromResult(new PrListReply([], null));

    /// <inheritdoc />
    public Task<PrSummaryReply?> GetSummaryAsync(string prId, PrRef pr, CancellationToken cancellationToken) => Task.FromResult<PrSummaryReply?>(null);

    /// <inheritdoc />
    public Task<PrChecksRollup> GetChecksAsync(PrRef pr, string headSha, CancellationToken cancellationToken) => Task.FromResult(PrChecksRollup.None);
}
