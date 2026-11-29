using Bazaar.Server.Knowledge.CompanyMemory;

namespace Bazaar.Server.CompanyMemory;

/// <summary>The index in memory: the fallback without a database, and the fake for tests.</summary>
public sealed class InMemoryDecisionLinkIndex : IDecisionLinkIndex
{
    private readonly object _gate = new();
    private IReadOnlyList<DecisionLink> _links = [];

    public Task ReplaceAllAsync(IReadOnlyList<DecisionLink> links, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(links);
        lock (_gate)
        {
            _links = [.. links];
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<DecisionLink>> LinksTouchingAsync(string path, CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<DecisionLink>>([.. _links
                .Where(l => l.FromDoc == path || l.ToDoc == path)
                .OrderBy(l => l.FromDoc, StringComparer.Ordinal)
                .ThenBy(l => l.ToDoc, StringComparer.Ordinal)]);
        }
    }
}
