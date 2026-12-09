using Bazaar.Server.ColumnSeal.Postgres;

namespace Bazaar.Server.ColumnSeal.Backfill;

/// <summary>
/// The tables the command can seal, merged from the feature modules' <see cref="IColumnBackfillContributor"/>s. The command names no
/// feature: a table exists here only because a feature contributed its spec. A table contributed twice has its specs joined.
/// </summary>
public sealed class ColumnBackfillRegistry
{
    private readonly SortedDictionary<string, List<CompositeColumnBackfillSpec>> _tables = new(StringComparer.Ordinal);

    /// <summary>Builds the registry. A spec whose table differs from its descriptor's table is a bug and is refused.</summary>
    public ColumnBackfillRegistry(IEnumerable<IColumnBackfillContributor> contributors)
    {
        ArgumentNullException.ThrowIfNull(contributors);
        foreach (var table in contributors.SelectMany(c => c.Tables))
        {
            if (table.Specs.Any(s => s.Table != table.Table))
                throw new ArgumentException($"A spec of '{table.Table}' names another table.", nameof(contributors));
            if (!_tables.TryGetValue(table.Table, out var specs))
                _tables[table.Table] = specs = [];
            specs.AddRange(table.Specs);
        }
    }

    /// <summary>The names of the tables, sorted.</summary>
    public IReadOnlyList<string> Names => [.. _tables.Keys];

    /// <summary>The specs of <paramref name="table"/>, or null when no feature contributed it.</summary>
    public IReadOnlyList<CompositeColumnBackfillSpec>? Find(string table) => _tables.TryGetValue(table, out var specs) ? specs : null;
}
