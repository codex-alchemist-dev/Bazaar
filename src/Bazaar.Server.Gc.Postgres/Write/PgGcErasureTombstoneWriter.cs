using Bazaar.Contracts.Gc;
using Bazaar.Erasure.Abstractions;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Write;
using Npgsql;

namespace Bazaar.Server.Gc.Postgres;

/// <summary>
/// Appends the <c>system</c> tombstone to every GC a person wrote in, after their key is destroyed (doc 01 "Personal data and
/// erasure", C01). One <c>system</c> event per GC goes through <see cref="IGcLogWriter"/>, the only way events enter the log, with
/// the system author and a per-person idempotency key, so a repeat run returns the original events and writes nothing new. The
/// payload names the erased person's id, which the log keeps in clear already (authorship stays); it holds no personal text.
/// An archived GC takes no events, so it is counted as skipped. The coordinator calls this only after the key was destroyed, so it first
/// clears the opened-key cache (<see cref="IDataKeyInvalidator"/>): a shred made through the coordinator takes effect at once in this process.
/// </summary>
public sealed class PgGcErasureTombstoneWriter(NpgsqlDataSource dataSource, IGcLogWriter writer, IDataKeyInvalidator? keyCache = null) : IErasureTombstoneWriter
{
    /// <summary>The <c>type</c> of the tombstone's JSON payload.</summary>
    public const string PayloadType = "erasure.tombstone";

    private const string _gcsSql = "SELECT DISTINCT gc_id FROM gc_event WHERE author_id = $1 ORDER BY gc_id";

    /// <inheritdoc />
    public async Task<ErasureTombstoneResult> AppendAsync(Guid personId, CancellationToken ct = default)
    {
        if (personId == Guid.Empty)
            throw new ArgumentException("A person id is required.", nameof(personId));

        // The key was destroyed before this call; drop every cached opened key so no body of the erased person opens from memory.
        keyCache?.InvalidateAll();

        var gcs = new List<Guid>();
        await using (var cmd = dataSource.CreateCommand(_gcsSql))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = personId });
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                gcs.Add(reader.GetGuid(0));
        }

        var appended = 0;
        var skipped = 0;
        foreach (var gcId in gcs)
        {
            try
            {
                await writer.AppendAsync(Request(gcId, personId), ct).ConfigureAwait(false);
                appended++;
            }
            catch (GcArchivedException)
            {
                skipped++;
            }
        }

        return new ErasureTombstoneResult(appended, skipped);
    }

    /// <summary>The tombstone for one GC. Public so tests can check the shape the log receives.</summary>
    public static AppendRequest Request(Guid gcId, Guid personId) =>
        new(gcId, GcEventKinds.System, AuthorKind.System, Guid.Empty, SourceTrust.System, "erasure-tombstone:" + personId.ToString("D"))
        {
            PayloadJson = "{\"type\":\"" + PayloadType + "\",\"person_id\":\"" + personId.ToString("D") + "\"}",
        };
}
