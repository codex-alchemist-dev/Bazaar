using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Server.Identity.Kek;

namespace Bazaar.Server.SealedStorage;

/// <summary>
/// The authenticated scope index (doc 61, WP9). It is kept in the reserved sealed scope <see cref="IndexScopeName"/>, one file
/// (<c>scopes</c>) holding the sorted scope names with a sequence that only increases. Because it is a scope like any other, it is
/// encrypted, listed in its own manifest, checked on every read and anchored; a rolled back or edited index is tamper.
/// </summary>
public sealed partial class SealedStore
{
    /// <summary>The reserved name of the scope that holds the index. <see cref="OpenScopeAsync"/> refuses it.</summary>
    public const string IndexScopeName = "sealed:index";

    private const string _indexFile = "scopes";
    private SemaphoreSlim IndexGate => GateFor("\u0001scope-index");
    private SealedScope? _indexScope;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SealedScopeIndexEntry>> ListScopesAsync(CancellationToken cancellationToken = default)
    {
        await IndexGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return (await LoadIndexAsync(cancellationToken).ConfigureAwait(false)).Entries.Values.OrderBy(e => e.Scope, StringComparer.Ordinal).ToList();
        }
        finally
        {
            IndexGate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<SealScopeIndexReport> VerifyScopeIndexAsync(CancellationToken cancellationToken = default)
    {
        var listed = await ListScopesAsync(cancellationToken).ConfigureAwait(false);
        var known = new HashSet<string>(StringComparer.Ordinal) { Path.GetFileName(DirectoryFor(IndexScopeName)) };
        var missing = new List<string>();
        foreach (var entry in listed)
        {
            known.Add(Path.GetFileName(DirectoryFor(entry.Scope)));
            if (!File.Exists(Path.Combine(DirectoryFor(entry.Scope), "scope.key")))
            {
                missing.Add(entry.Scope);
                await RecordAsync("seal.index.missing", entry.Scope, null, "The scope index lists this scope but its key header is gone.", cancellationToken).ConfigureAwait(false);
            }
        }

        var unlisted = Directory.Exists(_root)
            ? Directory.EnumerateDirectories(_root).Count(d => !known.Contains(Path.GetFileName(d)) && File.Exists(Path.Combine(d, "scope.key")))
            : 0;
        return new SealScopeIndexReport(listed.Count, missing, unlisted);
    }

    /// <summary>The scope names a KEK rewrap walks: every listed scope plus the index scope itself, in name order.</summary>
    internal async ValueTask<IReadOnlyList<string>> ScopeNamesForRewrapAsync(CancellationToken cancellationToken)
    {
        if (ReadKeyHeader(IndexScopeName) is null)
        {
            // No index yet (nothing was ever opened here): there is nothing to move, and a rewrap must not create one.
            return [];
        }

        var listed = await ListScopesAsync(cancellationToken).ConfigureAwait(false);
        return [.. listed.Select(e => e.Scope).Append(IndexScopeName).Order(StringComparer.Ordinal)];
    }

    /// <summary>The id of the KEK this store wraps new scope keys under (the active generation).</summary>
    internal string ActiveKekId => _kek.KekId;

    /// <summary>True when the index scope is already open (its keys are in memory), so it can be read whatever generation its header names.</summary>
    internal bool IndexScopeOpen => _indexScope is not null;

    private async ValueTask<bool> IsListedAsync(string scope, CancellationToken cancellationToken)
    {
        await IndexGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return (await LoadIndexAsync(cancellationToken).ConfigureAwait(false)).Entries.ContainsKey(scope);
        }
        finally
        {
            IndexGate.Release();
        }
    }

    private async ValueTask RegisterScopeAsync(string scope, bool adopted, CancellationToken cancellationToken)
    {
        var addedAt = _time.GetUtcNow();
        await IndexGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var index = await LoadIndexAsync(cancellationToken).ConfigureAwait(false);
            if (index.Entries.ContainsKey(scope))
            {
                return;
            }

            var next = index.Next;
            var entries = new Dictionary<string, SealedScopeIndexEntry>(index.Entries, StringComparer.Ordinal)
            {
                [scope] = new SealedScopeIndexEntry(scope, next, addedAt),
            };
            await StoreIndexAsync(index, entries, next + 1, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            IndexGate.Release();
        }

        if (adopted)
        {
            await RecordAsync("seal.index.adopted", scope, null, "A scope that was not in the scope index was listed on first open.", cancellationToken).ConfigureAwait(false);
        }
    }

    internal async ValueTask UnregisterScopeAsync(string scope, CancellationToken cancellationToken)
    {
        if (string.Equals(scope, IndexScopeName, StringComparison.Ordinal))
        {
            return;
        }

        await IndexGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var index = await LoadIndexAsync(cancellationToken).ConfigureAwait(false);
            if (!index.Entries.ContainsKey(scope))
            {
                return;
            }

            var entries = new Dictionary<string, SealedScopeIndexEntry>(index.Entries, StringComparer.Ordinal);
            entries.Remove(scope);
            await StoreIndexAsync(index, entries, index.Next, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            IndexGate.Release();
        }
    }

    private async ValueTask<IndexState> LoadIndexAsync(CancellationToken cancellationToken)
    {
        var scope = await OpenIndexScopeAsync(cancellationToken).ConfigureAwait(false);
        var file = await scope.ReadAsync(_indexFile, cancellationToken).ConfigureAwait(false);
        if (file is null)
        {
            return new IndexState(0, 1, new Dictionary<string, SealedScopeIndexEntry>(StringComparer.Ordinal));
        }

        try
        {
            using var document = JsonDocument.Parse(file.Content);
            var root = document.RootElement;
            if (root.GetProperty("v").GetInt32() != 1)
            {
                throw new JsonException("Unknown index version.");
            }

            var entries = new Dictionary<string, SealedScopeIndexEntry>(StringComparer.Ordinal);
            foreach (var item in root.GetProperty("scopes").EnumerateArray())
            {
                var name = item.GetProperty("scope").GetString() ?? throw new JsonException("Scope name missing.");
                entries.Add(name, new SealedScopeIndexEntry(name, item.GetProperty("sequence").GetInt64(), item.GetProperty("registeredAt").GetDateTimeOffset()));
            }

            return new IndexState(file.Generation, root.GetProperty("next").GetInt64(), entries);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw await FailAsync(IndexScopeName, _indexFile, "The scope index is authentic but malformed.", cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask StoreIndexAsync(IndexState current, Dictionary<string, SealedScopeIndexEntry> entries, long next, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream();
        await using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", 1);
            writer.WriteNumber("next", next);
            writer.WriteStartArray("scopes");
            foreach (var entry in entries.Values.OrderBy(e => e.Scope, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("scope", entry.Scope);
                writer.WriteNumber("sequence", entry.Sequence);
                writer.WriteString("registeredAt", entry.RegisteredAt.ToString("O", CultureInfo.InvariantCulture));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        var scope = await OpenIndexScopeAsync(cancellationToken).ConfigureAwait(false);
        await scope.WriteAsync(_indexFile, stream.ToArray(), current.Generation, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<SealedScope> OpenIndexScopeAsync(CancellationToken cancellationToken)
    {
        // Held open for the store's life: its keys stay in memory like any open scope, and every read still authenticates the manifest.
        return _indexScope ??= await OpenScopeCoreAsync(IndexScopeName, registerInIndex: false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The key header of a scope: the KEK id and the wrapped key, or <c>null</c> when it is missing or malformed.</summary>
    internal (string KekId, byte[] Wrapped)? ReadKeyHeader(string scope) => ReadKeyHeaderAt(_root, scope);

    /// <summary>Reads a key header under <paramref name="root"/> without a store (no KEK, no anchor), for code that must look before it opens.</summary>
    internal static (string KekId, byte[] Wrapped)? ReadKeyHeaderAt(string root, string scope)
    {
        var path = Path.Combine(DirectoryUnder(root, scope), "scope.key");
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is < 6 or > 4096)
            {
                return null;
            }

            var bytes = File.ReadAllBytes(path);
            return !bytes.AsSpan(0, 4).SequenceEqual(SealFormat.KeyMagic) || bytes[4] != SealFormat.Version || bytes.Length < 6 + bytes[5]
                ? null
                : (Encoding.UTF8.GetString(bytes, 6, bytes[5]), bytes[(6 + bytes[5])..]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Replaces a scope's wrapped key when the header still holds <paramref name="expected"/> (compare-and-set), then records the new KEK
    /// id. The header is written beside the old one and renamed over it, so a crash leaves one whole header. Data files are untouched.
    /// </summary>
    internal async ValueTask<bool> ReplaceKeyHeaderAsync(string scope, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken cancellationToken, TimeSpan? busyAfter = null)
    {
        if (Encoding.UTF8.GetByteCount(kekId) is 0 or > 255)
        {
            throw new ArgumentException("The KEK id must be 1 to 255 UTF-8 bytes.", nameof(kekId));
        }

        var gate = GateFor(scope);
        if (busyAfter is { } wait)
        {
            // Online re-wrap: a scope in use is a deferral (the same per-scope gate every scope operation takes), never a wait without end.
            if (!await gate.WaitAsync(wait, cancellationToken).ConfigureAwait(false))
            {
                throw new KekRewrapBusyException("A sealed scope is in use; its key header will be re-wrapped on the next run.");
            }
        }
        else
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            if (ReadKeyHeader(scope) is not { } header || !CryptographicOperations.FixedTimeEquals(header.Wrapped, expected.Span))
            {
                return false;
            }

            var keyPath = Path.Combine(DirectoryFor(scope), "scope.key");
            var temp = $"{keyPath}.{Guid.NewGuid():N}.tmp";
            await SealFormat.WriteDurableAsync(temp, EncodeKeyHeader(kekId, replacement.Span), cancellationToken).ConfigureAwait(false);
            File.Move(temp, keyPath, overwrite: true);
            await RecordAsync("seal.rewrap", scope, null, "The scope key was re-wrapped under a new KEK.", cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    private sealed record IndexState(long Generation, long Next, Dictionary<string, SealedScopeIndexEntry> Entries);
}
