namespace Bazaar.Server.Twin;

/// <summary>
/// The Twin fact index in process memory (doc 25). Used when the host has no database: facts live for the life of the process and
/// are rebuilt from their sources. Thread-safe. Postgres replaces it through <c>AddBazaarTwinPostgres</c>.
/// </summary>
public sealed class InMemoryTwinFactStore : ITwinFactStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, TwinFactEntry> _facts = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task UpsertAsync(IReadOnlyList<TwinFactEntry> facts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(facts);
        foreach (var fact in facts)
        {
            Validate(fact);
        }

        lock (_gate)
        {
            foreach (var fact in facts)
            {
                _facts[fact.Key] = fact;
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task ReplaceProjectAsync(string projectId, IReadOnlyList<TwinFactEntry> facts, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(facts);
        foreach (var fact in facts)
        {
            Validate(fact);
            if (!string.Equals(fact.ProjectId, projectId, StringComparison.Ordinal))
            {
                throw new ArgumentException("Every fact must belong to the project being replaced.", nameof(facts));
            }
        }

        lock (_gate)
        {
            var keep = facts.Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var (key, existing) in _facts.ToArray())
            {
                if (string.Equals(existing.ProjectId, projectId, StringComparison.Ordinal)
                    && !keep.Contains(key)
                    && existing.State != TwinFactState.Superseded)
                {
                    _facts[key] = existing with { State = TwinFactState.Superseded };
                }
            }

            foreach (var fact in facts)
            {
                _facts[fact.Key] = fact with { State = TwinFactState.Active };
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task MarkProjectStaleAsync(string projectId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        lock (_gate)
        {
            foreach (var (key, existing) in _facts.ToArray())
            {
                if (string.Equals(existing.ProjectId, projectId, StringComparison.Ordinal) && existing.State == TwinFactState.Active)
                {
                    _facts[key] = existing with { State = TwinFactState.Stale };
                }
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<TwinFactEntry>> ListAsync(string projectId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        lock (_gate)
        {
            IReadOnlyList<TwinFactEntry> result = _facts.Values
                .Where(f => string.Equals(f.ProjectId, projectId, StringComparison.Ordinal))
                .OrderBy(f => f.Kind, StringComparer.Ordinal)
                .ThenBy(f => f.Subject, StringComparer.Ordinal)
                .ToArray();
            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ListProjectsAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            IReadOnlyList<string> result = _facts.Values.Select(f => f.ProjectId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            return Task.FromResult(result);
        }
    }

    private static void Validate(TwinFactEntry fact)
    {
        ArgumentNullException.ThrowIfNull(fact);
        ArgumentException.ThrowIfNullOrWhiteSpace(fact.ProjectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(fact.Kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(fact.Subject);
    }
}
