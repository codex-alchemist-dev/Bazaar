namespace Bazaar.Server.ColumnSeal.Postgres;

/// <summary>
/// A plain column that a backfill fills from the old plain value in the same UPDATE as the seal (doc 63 section 9: the fields a payload had
/// held that SQL reads, such as <c>task_events.to_state</c>). <see cref="From"/> gets the old plain text and returns the parameter value.
/// </summary>
public sealed record DerivedColumn(string Column, Func<string, object?> From);

/// <summary>An append-only table that may be re-sealed, with the names of the row triggers that guard it. A name here is code, never input.</summary>
public sealed record AppendOnlyTable(string Table, IReadOnlyList<string> Triggers);

/// <summary>
/// The code allowlist of append-only tables whose old plain rows may be sealed by the privileged backfill (doc 63 section 9, "Append-only
/// tables", PROPOSED). Every other append-only table (the GC log, hash-chained tables, the audit log) is out of scope and is refused.
/// Only the row triggers are listed: the BEFORE TRUNCATE statement triggers stay enabled and are never touched.
/// </summary>
public static class AppendOnlyBackfillAllowlist
{
    /// <summary>The row trigger of <c>task_events</c>.</summary>
    public const string TaskEventsAppendOnly = "task_events_append_only";

    /// <summary>The row trigger of <c>entry_ref</c>, cloned by PostgreSQL to every partition.</summary>
    public const string EntryRefAppendOnly = "entry_ref_append_only";

    /// <summary>The row trigger of <c>ryusei_fire</c>.</summary>
    public const string RyuseiFireAppendOnly = "ryusei_fire_append_only";

    /// <summary>The row trigger of <c>broker_revocation</c>; its BEFORE TRUNCATE guard stays enabled.</summary>
    public const string BrokerRevocationAppendOnly = "broker_revocation_append_only";

    /// <summary>The tables that may be re-sealed this way.</summary>
    public static IReadOnlyList<AppendOnlyTable> All { get; } =
    [
        new("task_events", [TaskEventsAppendOnly]),
        new("entry_ref", [EntryRefAppendOnly]),
        new("ryusei_fire", [RyuseiFireAppendOnly]),
        new("broker_revocation", [BrokerRevocationAppendOnly]),
    ];

    /// <summary>The allowlist entry for <paramref name="table"/>, or null when the table is not on it.</summary>
    public static AppendOnlyTable? Find(string table) => All.FirstOrDefault(t => t.Table == table);

    /// <summary>True when <paramref name="candidate"/> is exactly an allowlist entry (same table, same trigger names).</summary>
    public static bool IsAllowed(AppendOnlyTable candidate) =>
        Find(candidate.Table) is { } known && known.Triggers.SequenceEqual(candidate.Triggers, StringComparer.Ordinal);
}

/// <summary>A backfill run was refused before it changed anything, or a safety check failed. The message is one safe line (no content).</summary>
public sealed class ColumnBackfillRefusedException : Exception
{
    /// <summary>Creates a refusal.</summary>
    public ColumnBackfillRefusedException(string message)
        : base(message)
    {
    }
}

/// <summary>Hears a backfill's progress. Counts and names only, never row content: the operator command turns these into audit entries.</summary>
public interface IColumnBackfillObserver
{
    /// <summary>One batch committed: <paramref name="rows"/> rows of <paramref name="table"/> had <paramref name="column"/> sealed.</summary>
    ValueTask BatchSealedAsync(string table, string column, long rows, CancellationToken cancellationToken);
}

/// <summary>One backfillable table: every plain column of it that is sealed, as specs that share a table.</summary>
public sealed record ColumnBackfillTable(string Table, IReadOnlyList<CompositeColumnBackfillSpec> Specs)
{
    /// <summary>A table with a single-key spec; it is run as a composite spec of one key column.</summary>
    public static ColumnBackfillTable Of(ColumnBackfillSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return new(spec.Table, [new CompositeColumnBackfillSpec(
            spec.Table, [spec.KeyColumn], spec.PlainColumn, spec.CiphertextColumn, spec.NonceColumn, spec.KeyIdColumn,
            spec.ExtraSelects,
            (keys, extras) => spec.ContextFor(long.Parse(keys[0], System.Globalization.CultureInfo.InvariantCulture), extras))]);
    }
}

/// <summary>
/// How a feature module makes its seal backfill specs reachable by the operator command <c>storage seal-backfill</c> without the command
/// naming the feature. A feature's Postgres project implements this once; the host lists the implementation in its distribution manifest
/// under the role <c>column-backfill</c>. Implementations have a public parameterless constructor and hold no state.
/// </summary>
public interface IColumnBackfillContributor
{
    /// <summary>The tables of this feature that have plain values to seal.</summary>
    IReadOnlyList<ColumnBackfillTable> Tables { get; }
}
