using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Bazaar.Server.StatusIncidents.Abstractions;

namespace Bazaar.Server.StatusIncidents;

/// <summary>One record of the edit journal (doc 77 section 7.4): JSON lines with a hash chain, like the journal of doc 46 section 6.5.</summary>
public sealed record JournalRecord(long Seq, DateTimeOffset At, string Actor, string Kind, string Payload, string PrevHash, string Hash);

/// <summary>
/// The module's own <c>status-cache/</c> directory (doc 77 section 7.4): the last good bundle and an append-only, hash-chained journal
/// of authoring actions. If Postgres is unreachable the module still serves the cached bundle and accepts an update, which is
/// journalled and replayed idempotently, by record hash, when the store returns. Separate from Kodo's journal spill on purpose: a status
/// edit must be possible when Kodo is unhealthy. Writes are write-to-temp then rename.
/// </summary>
public sealed class StatusLocalCache(string directory) : IDisposable
{
    private const string _bundleDir = "bundle";
    private const string _metaFile = "bundle.json";
    private const string _journalFile = "journal.jsonl";
    private const string _replayedFile = "journal.replayed";
    private static readonly string _genesis = new('0', 64);
    private readonly SemaphoreSlim _lock = new(1, 1);

    public string Directory { get; } = directory ?? throw new ArgumentNullException(nameof(directory));

    public void Dispose() => _lock.Dispose();

    public async ValueTask SaveBundleAsync(SnapshotBundle bundle, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var root = Path.Combine(Directory, _bundleDir);
            System.IO.Directory.CreateDirectory(root);
            var meta = new JsonObject
            {
                ["bundleId"] = bundle.BundleId,
                ["generatedAt"] = SnapshotJson.Time(bundle.GeneratedAt),
                ["validUntil"] = SnapshotJson.Time(bundle.ValidUntil),
                ["files"] = new JsonArray([.. bundle.Files.Select(f => (JsonNode)new JsonObject { ["path"] = f.Path, ["type"] = f.ContentType })]),
            };
            foreach (var file in bundle.Files)
            {
                await WriteAtomicAsync(SafePath(root, file.Path), file.Bytes, ct).ConfigureAwait(false);
            }

            await WriteAtomicAsync(Path.Combine(Directory, _metaFile), Encoding.UTF8.GetBytes(meta.ToJsonString()), ct).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>The last good bundle, or null when none was saved or its files fail their recorded paths.</summary>
    public async ValueTask<SnapshotBundle?> LoadBundleAsync(CancellationToken ct)
    {
        var metaPath = Path.Combine(Directory, _metaFile);
        if (!File.Exists(metaPath))
        {
            return null;
        }

        var meta = JsonNode.Parse(await File.ReadAllTextAsync(metaPath, ct).ConfigureAwait(false)) as JsonObject;
        if (meta is null || meta["files"] is not JsonArray list)
        {
            return null;
        }

        var root = Path.Combine(Directory, _bundleDir);
        var files = new List<SnapshotFile>();
        foreach (var entry in list.OfType<JsonObject>())
        {
            var path = entry["path"]!.GetValue<string>();
            var bytes = await File.ReadAllBytesAsync(SafePath(root, path), ct).ConfigureAwait(false);
            files.Add(new SnapshotFile(path, bytes, entry["type"]!.GetValue<string>(), Convert.ToHexStringLower(SHA256.HashData(bytes))));
        }

        return new SnapshotBundle(
            meta["bundleId"]!.GetValue<string>(),
            DateTimeOffset.Parse(meta["generatedAt"]!.GetValue<string>(), CultureInfo.InvariantCulture),
            DateTimeOffset.Parse(meta["validUntil"]!.GetValue<string>(), CultureInfo.InvariantCulture),
            files);
    }

    /// <summary>Appends one record to the journal and returns it.</summary>
    public async ValueTask<JournalRecord> AppendJournalAsync(string actor, string kind, string payload, DateTimeOffset at, CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var existing = await ReadLinesAsync(ct).ConfigureAwait(false);
            var prev = existing.Count == 0 ? null : existing[^1];
            var seq = (prev?.Seq ?? 0) + 1;
            var prevHash = prev?.Hash ?? _genesis;
            var record = new JournalRecord(seq, at, actor, kind, payload, prevHash, HashOf(seq, at, actor, kind, payload, prevHash));
            var line = new JsonObject
            {
                ["seq"] = record.Seq,
                ["at"] = SnapshotJson.Time(at),
                ["actor"] = actor,
                ["kind"] = kind,
                ["payload"] = payload,
                ["prev"] = prevHash,
                ["hash"] = record.Hash,
            }.ToJsonString();
            await File.AppendAllTextAsync(Path.Combine(Directory, _journalFile), line + "\n", ct).ConfigureAwait(false);
            return record;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async ValueTask<IReadOnlyList<JournalRecord>> ReadJournalAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await ReadLinesAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>True when every record's hash and back-link check out. A tampered or truncated-in-the-middle journal is not trusted.</summary>
    public async ValueTask<bool> VerifyJournalAsync(CancellationToken ct)
    {
        var records = await ReadJournalAsync(ct).ConfigureAwait(false);
        var prev = _genesis;
        foreach (var r in records)
        {
            if (r.PrevHash != prev || r.Hash != HashOf(r.Seq, r.At, r.Actor, r.Kind, r.Payload, r.PrevHash))
            {
                return false;
            }

            prev = r.Hash;
        }

        return true;
    }

    /// <summary>
    /// Applies every journal record that has not been replayed, in order, then records its hash so a second replay (or a crash in the
    /// middle of one) applies nothing twice. Stops at the first record whose apply throws. A broken chain replays nothing.
    /// </summary>
    public async ValueTask<int> ReplayAsync(Func<JournalRecord, CancellationToken, ValueTask> apply, CancellationToken ct)
    {
        if (!await VerifyJournalAsync(ct).ConfigureAwait(false))
        {
            return 0;
        }

        var records = await ReadJournalAsync(ct).ConfigureAwait(false);
        var replayedPath = Path.Combine(Directory, _replayedFile);
        var done = File.Exists(replayedPath)
            ? (await File.ReadAllLinesAsync(replayedPath, ct).ConfigureAwait(false)).ToHashSet(StringComparer.Ordinal)
            : [];
        var count = 0;
        foreach (var record in records.Where(r => !done.Contains(r.Hash)))
        {
            await apply(record, ct).ConfigureAwait(false);
            await File.AppendAllTextAsync(replayedPath, record.Hash + "\n", ct).ConfigureAwait(false);
            count++;
        }

        return count;
    }

    private async ValueTask<List<JournalRecord>> ReadLinesAsync(CancellationToken ct)
    {
        var path = Path.Combine(Directory, _journalFile);
        var result = new List<JournalRecord>();
        if (!File.Exists(path))
        {
            return result;
        }

        foreach (var line in await File.ReadAllLinesAsync(path, ct).ConfigureAwait(false))
        {
            if (line.Length == 0)
            {
                continue;
            }

            var o = JsonNode.Parse(line)!.AsObject();
            result.Add(new JournalRecord(
                o["seq"]!.GetValue<long>(),
                DateTimeOffset.Parse(o["at"]!.GetValue<string>(), CultureInfo.InvariantCulture),
                o["actor"]!.GetValue<string>(),
                o["kind"]!.GetValue<string>(),
                o["payload"]!.GetValue<string>(),
                o["prev"]!.GetValue<string>(),
                o["hash"]!.GetValue<string>()));
        }

        return result;
    }

    private static string HashOf(long seq, DateTimeOffset at, string actor, string kind, string payload, string prev)
    {
        var text = string.Join('\n', seq.ToString(CultureInfo.InvariantCulture), SnapshotJson.Time(at), actor, kind, payload, prev);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static string SafePath(string root, string relative)
    {
        var full = Path.GetFullPath(Path.Combine(root, relative));
        return full.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? full
            : throw new InvalidOperationException("A bundle path escapes the cache directory.");
    }

    private static async ValueTask WriteAtomicAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken ct)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await File.WriteAllBytesAsync(temp, bytes.ToArray(), ct).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);
    }
}
