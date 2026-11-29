namespace Bazaar.Server.Calendar;

/// <summary>
/// Storage for <c>calendar_event</c> rows. The feature keeps this seam so the service holds no database code; the Postgres
/// provider (<c>Bazaar.Server.Calendar.Postgres</c>) implements it.
/// </summary>
public interface ICalendarEventStore
{
    /// <summary>Reads one event without locking it.</summary>
    Task<CalendarEventRecord?> GetAsync(Guid id, CancellationToken ct);

    /// <summary>Lists events that overlap the half-open range [<paramref name="from"/>, <paramref name="until"/>), optionally for one agent.</summary>
    Task<IReadOnlyList<CalendarEventRecord>> ListOverlappingAsync(DateTimeOffset from, DateTimeOffset until, Guid? agentId, CancellationToken ct);

    /// <summary>
    /// Runs <paramref name="work"/> in one store transaction. The transaction commits when <paramref name="work"/> returns and
    /// rolls back when it throws. The work locks and writes rows through <see cref="ICalendarEventWrite"/>.
    /// </summary>
    Task<T> WriteAsync<T>(Func<ICalendarEventWrite, Task<T>> work, CancellationToken ct);
}

/// <summary>The row operations available inside one <see cref="ICalendarEventStore.WriteAsync{T}"/> transaction.</summary>
public interface ICalendarEventWrite
{
    /// <summary>Reads one event and locks its row until the transaction ends.</summary>
    Task<CalendarEventRecord?> GetForUpdateAsync(Guid id, CancellationToken ct);

    /// <summary>Inserts a new row. Throws on a duplicate id.</summary>
    Task InsertAsync(CalendarEventRecord record, CancellationToken ct);

    /// <summary>Writes a new version of a row if its stored version is still <paramref name="expectedVersion"/>. Returns false when it is not.</summary>
    Task<bool> UpdateAsync(CalendarEventRecord record, long expectedVersion, CancellationToken ct);
}
