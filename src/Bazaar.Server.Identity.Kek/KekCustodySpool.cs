using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Identity.Kek;

/// <summary>
/// A local append-only file of KEK custody events (doc 48 section 5.7, PROPOSED). The KEK opens before the database may start, so a
/// custody event cannot be written to the audit log at that moment. It is written here first, flushed to disk before the open goes on;
/// if the write fails the open fails, as section 5 requires. <see cref="KekCustodySpoolFlusher"/> copies the lines into the audit log
/// once the database is up, in order, and removes them. Each line carries a stable <c>spoolId</c> that is also written into the audit
/// payload, so a crash between the audit write and the removal can repeat an entry but never lose or reorder one, and the repeat is
/// recognisable by its id.
/// </summary>
public sealed class KekCustodySpool(string path, TimeProvider? time = null) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public string Path => path;

    public void Dispose() => _gate.Dispose();

    /// <summary>Appends one event and forces it to disk. Throws when the line cannot be written.</summary>
    public async ValueTask AppendAsync(KekCustodyAuditEvent e, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentException.ThrowIfNullOrWhiteSpace(e.Kind);
        var line = JsonSerializer.Serialize(new SpoolLine(Guid.CreateVersion7().ToString("N"), e.At, e.Kind, e.KeyringKind, e.Detail), SpoolJson.Default.SpoolLine) + "\n";
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
            await using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, 1, FileOptions.WriteThrough);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(line), ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
            stream.Flush(flushToDisk: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Copies every spooled event into <paramref name="log"/> in order, then removes what was copied. Returns how many were written.</summary>
    public async Task<int> FlushAsync(IAuditLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(path))
            {
                return 0;
            }

            var lines = await File.ReadAllLinesAsync(path, ct).ConfigureAwait(false);
            var written = 0;
            foreach (var raw in lines)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    written++;
                    continue;
                }

                SpoolLine? line;
                try
                {
                    line = JsonSerializer.Deserialize(raw, SpoolJson.Default.SpoolLine);
                }
                catch (JsonException)
                {
                    line = null;
                }

                // A damaged line is kept as a spool-corruption entry rather than dropped: custody history is never silently lost.
                var entry = line is null
                    ? new AuditEntry(_time.GetUtcNow(), "kek", "kek.custody_spool.unreadable_line", Payload(("length", raw.Length.ToString(CultureInfo.InvariantCulture))))
                    : new AuditEntry(line.At, "kek", line.Kind, Payload(("keyring", line.Keyring), ("detail", line.Detail), ("spoolId", line.Id)));
                await log.AppendAsync(entry, ct).ConfigureAwait(false);
                written++;
                // Rewrite the rest after each append so a crash repeats at most the line being removed.
                await File.WriteAllLinesAsync(path, lines.Skip(written), ct).ConfigureAwait(false);
            }

            File.Delete(path);
            return written;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string Payload(params (string Name, string Value)[] fields)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var (name, value) in fields)
            {
                writer.WriteString(name, value);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}

internal sealed record SpoolLine(string Id, DateTimeOffset At, string Kind, string Keyring, string Detail);

[JsonSerializable(typeof(SpoolLine))]
internal sealed partial class SpoolJson : JsonSerializerContext;

/// <summary>An <see cref="IKekCustodyAuditSink"/> that records to the <see cref="KekCustodySpool"/>. It needs no database.</summary>
public sealed class SpoolingKekCustodyAuditSink(KekCustodySpool spool) : IKekCustodyAuditSink
{
    public ValueTask RecordAsync(KekCustodyAuditEvent auditEvent, CancellationToken cancellationToken) => spool.AppendAsync(auditEvent, cancellationToken);
}

/// <summary>Copies the spooled custody events into the audit log once it can be reached, and retries until it can.</summary>
public sealed partial class KekCustodySpoolFlusher(KekCustodySpool spool, IServiceProvider services, ILogger<KekCustodySpoolFlusher>? logger = null) : BackgroundService
{
    private static readonly TimeSpan _retry = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var log = logger ?? NullLogger<KekCustodySpoolFlusher>.Instance;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Resolved here, not in the constructor: the audit log needs the database, which waits for the KEK to open.
                var audit = (IAuditLog?)services.GetService(typeof(IAuditLog));
                if (audit is not null && await spool.FlushAsync(audit, stoppingToken).ConfigureAwait(false) >= 0 && !File.Exists(spool.Path))
                {
                    // Later events (a rotation, a fallback) are flushed by the next pass; keep a slow pass running.
                    await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken).ConfigureAwait(false);
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // The flusher must survive a database that is not up yet.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                NotReachable(log, ex, spool.Path);
            }

            await Task.Delay(_retry, stoppingToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "KEK custody spool: the audit log is not reachable yet; the events stay in {Path} and the flush is retried.")]
    private static partial void NotReachable(ILogger logger, Exception ex, string path);
}
