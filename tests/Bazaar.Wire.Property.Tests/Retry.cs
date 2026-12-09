using Npgsql;

namespace Bazaar.WireProperties;

/// <summary>
/// Retries a database call whose connection broke under it (<see cref="NpgsqlException"/>, <see cref="IOException"/>). Every call it wraps is
/// idempotent: appends and edits carry a client message id (doc 01), reads change nothing. The count of retries is kept so a run
/// that needed many shows it in the test output (GAPS.md, row 1).
/// </summary>
internal static class Retry
{
    private static int _retries;

    public static int Count => Volatile.Read(ref _retries);

    public static async Task<T> AsyncCall<T>(Func<Task<T>> call, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await call();
            }
            catch (Exception ex) when (attempt < 6 && (ex is NpgsqlException or IOException or InvalidOperationException))
            {
                Interlocked.Increment(ref _retries);
                await Task.Delay(20 * attempt, ct);
            }
        }
    }
}
