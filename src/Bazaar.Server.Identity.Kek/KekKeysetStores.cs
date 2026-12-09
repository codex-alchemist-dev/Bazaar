using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Server.Identity.Kek;

/// <summary>Atomic, flushed, owner-only file replacement shared by the keyset stores.</summary>
internal static class KekAtomicFile
{
    /// <summary>Writes <paramref name="content"/> to a private temp file, flushes it, and renames it over <paramref name="path"/> (one atomic step), then syncs the directory.</summary>
    public static void Write(string path, byte[] content)
    {
        var directory = Path.GetDirectoryName(path) ?? throw new ArgumentException("The path has no directory.", nameof(path));
        KekKeyFile.CreateKeyDirectory(directory);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(temp, options))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: true);
            DirectorySync.Flush(directory);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    /// <summary>Overwrites a file with zeros and removes it. Best effort: the name is removed even when the wipe fails.</summary>
    public static void Wipe(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            var length = new FileInfo(path).Length;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                stream.Write(new byte[length]);
                stream.Flush(flushToDisk: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the delete below still removes the name.
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unremovable leftover is reported by the caller's next load, which never lists it.
        }
    }
}

/// <summary>
/// The keyset of the <c>file</c> KEK, in one sibling file sealed the same way as the key file (doc 14, "Versioned KEK ids"). With no keyring the
/// file is the protected plain file, owner-only like the key file; with a keyring (the key file is sealed) the codec bytes are sealed under their own
/// keyring entry, named like the key file's entry plus <c>-keyset</c>, so the key file's entry and key commitment are never touched. The file carries
/// the keys of generations 2 and up, their states and the active pointer; generation 1's key stays in the key file. A sealed key file never pairs with
/// a plain keyset file, and the reverse: either is refused (fail closed, no downgrade).
/// Layout: <c>"BZKE" | version 1 | mode (0 plain, 1 keyring) | [kind length | kind | entry length | entry] | payload</c>.
/// </summary>
public sealed class SealedFileKeysetStore : IKekKeysetStore
{
    /// <summary>The suffix of the keyset file next to the key file.</summary>
    public const string FileSuffix = ".keyset";

    private const byte _version = 1;
    private static readonly byte[] _magic = "BZKE"u8.ToArray();
    private readonly string _path;
    private readonly IKekKeyring? _keyring;
    private readonly string? _entry;
    private readonly string _baseKekId;

    /// <param name="path">The keyset file.</param>
    /// <param name="keyring">The keyring that seals the key file, or null when the key file is the plain protected file.</param>
    /// <param name="entry">The keyring entry for the keyset (required with a keyring).</param>
    /// <param name="baseKekId">The provider's base KEK id, bound into the sealed bytes.</param>
    public SealedFileKeysetStore(string path, IKekKeyring? keyring, string? entry, string baseKekId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseKekId);
        if (keyring is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(entry);
        }

        _path = path;
        _keyring = keyring;
        _entry = entry;
        _baseKekId = baseKekId;
    }

    /// <summary>The keyset file for a key file.</summary>
    public static string PathFor(string keyPath) => keyPath + FileSuffix;

    /// <inheritdoc />
    public async ValueTask<KekKeysetState?> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_path))
        {
            return null;
        }

        var stored = await File.ReadAllBytesAsync(_path, cancellationToken).ConfigureAwait(false);
        byte[]? codec = null;
        try
        {
            codec = await OpenAsync(stored, cancellationToken).ConfigureAwait(false);
            var state = KekKeysetCodec.Decode(codec, out var hasKeys);
            if (!hasKeys || state.Entries.Any(e => e.Generation != 1 && e.Key is null))
            {
                throw new InvalidDataException("The KEK keyset file holds no keys.");
            }

            return state;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(stored);
            if (codec is not null)
            {
                CryptographicOperations.ZeroMemory(codec);
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask SaveAsync(KekKeysetState state, CancellationToken cancellationToken)
    {
        var codec = KekKeysetCodec.Encode(state, includeKeys: true);
        try
        {
            var file = await SealAsync(codec, cancellationToken).ConfigureAwait(false);
            KekAtomicFile.Write(_path, file);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(codec);
        }
    }

    private async ValueTask<byte[]> SealAsync(byte[] codec, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream();
        stream.Write(_magic);
        stream.WriteByte(_version);
        if (_keyring is null)
        {
            stream.WriteByte(0);
            stream.Write(codec);
            return stream.ToArray();
        }

        var kind = Encoding.UTF8.GetBytes(_keyring.Kind);
        var entry = Encoding.UTF8.GetBytes(_entry!);
        if (kind.Length is 0 or > 255 || entry.Length is 0 or > 255)
        {
            throw new KekKeyringException("The keyring kind and entry name must be 1 to 255 UTF-8 bytes.");
        }

        var payload = await _keyring.SealAsync(_entry!, codec, Aad(_keyring.Kind, _entry!), cancellationToken).ConfigureAwait(false);
        stream.WriteByte(1);
        stream.WriteByte((byte)kind.Length);
        stream.Write(kind);
        stream.WriteByte((byte)entry.Length);
        stream.Write(entry);
        stream.Write(payload);

        // Verify before the file replaces the keyset: the bytes as written must open to the same content.
        var written = stream.ToArray();
        var check = await OpenAsync(written, cancellationToken).ConfigureAwait(false);
        var same = CryptographicOperations.FixedTimeEquals(check, codec);
        CryptographicOperations.ZeroMemory(check);
        if (!same)
        {
            throw new KekKeyringException("The keyring did not return the keyset it sealed; the keyset file was not changed.");
        }

        return written;
    }

    private async ValueTask<byte[]> OpenAsync(byte[] stored, CancellationToken cancellationToken)
    {
        if (stored.Length < _magic.Length + 2 || !stored.AsSpan(0, _magic.Length).SequenceEqual(_magic) || stored[_magic.Length] != _version)
        {
            throw new InvalidDataException("The KEK keyset file is malformed.");
        }

        var mode = stored[_magic.Length + 1];
        var at = _magic.Length + 2;
        if (mode == 0)
        {
            if (_keyring is not null)
            {
                throw new KekKeyringException("The KEK key file is sealed by an OS keyring but the keyset file is plain, so it may have been replaced. Restore the keyset file from backup.");
            }

            return stored[at..];
        }

        if (mode != 1)
        {
            throw new InvalidDataException("The KEK keyset file is malformed.");
        }

        if (_keyring is null)
        {
            throw new KekKeyringException("The KEK keyset file is sealed by an OS keyring that is not usable now; Bazaar does not fall back to another key.");
        }

        if (stored.Length < at + 1)
        {
            throw new InvalidDataException("The KEK keyset file is malformed.");
        }

        var kindLength = stored[at++];
        if (kindLength == 0 || stored.Length < at + kindLength + 1)
        {
            throw new InvalidDataException("The KEK keyset file is malformed.");
        }

        var strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        string kind;
        string entry;
        try
        {
            kind = strict.GetString(stored, at, kindLength);
            at += kindLength;
            var entryLength = stored[at++];
            if (entryLength == 0 || stored.Length < at + entryLength)
            {
                throw new InvalidDataException("The KEK keyset file is malformed.");
            }

            entry = strict.GetString(stored, at, entryLength);
            at += entryLength;
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("The KEK keyset file is malformed.", ex);
        }

        if (!string.Equals(kind, _keyring.Kind, StringComparison.Ordinal))
        {
            throw new KekKeyringException($"The KEK keyset file is sealed by keyring '{kind}', not by this host's '{_keyring.Kind}'.");
        }

        return await _keyring.OpenAsync(entry, stored.AsMemory(at), Aad(kind, entry), cancellationToken).ConfigureAwait(false);
    }

    private byte[] Aad(string kind, string entry) => Encoding.UTF8.GetBytes($"bazaar.kek.keyset.v1|{kind}|{entry}|{_baseKekId}");
}

/// <summary>
/// The keyset of the <c>dpapi</c> and <c>tpm</c> KEKs (doc 14, "Versioned KEK ids"): one protected or sealed blob per generation 2 and up
/// (<c>&lt;key file&gt;.g&lt;N&gt;</c>, protected with the same facility as the key file) and one metadata file (<c>&lt;key file&gt;.keyset</c>, no key
/// material) that holds the states and the active pointer. A save writes the new blobs first and replaces the metadata last in one atomic rename, so a
/// crash leaves the old pointer (a new blob with no metadata entry is an orphan that is never read and is overwritten when its number comes up).
/// The metadata file is not itself protected: whoever can write the key root can move the pointer, as they could replace the key file.
/// </summary>
public sealed class BlobKeysetStore : IKekKeysetStore
{
    private readonly string _metadataPath;
    private readonly Func<int, string> _blobPath;
    private readonly Func<byte[], byte[]> _seal;
    private readonly Func<byte[], byte[]> _open;
    private readonly HashSet<int> _onDisk = [];

    /// <param name="metadataPath">The metadata file.</param>
    /// <param name="blobPath">The blob file of a generation.</param>
    /// <param name="seal">Protects a 32-byte key (DPAPI, or the TPM sealer with its proof round trip).</param>
    /// <param name="open">Opens a protected key; throws when the blob is not valid on this host.</param>
    public BlobKeysetStore(string metadataPath, Func<int, string> blobPath, Func<byte[], byte[]> seal, Func<byte[], byte[]> open)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(metadataPath);
        _metadataPath = metadataPath;
        _blobPath = blobPath;
        _seal = seal;
        _open = open;
    }

    /// <summary>The metadata file for a key file.</summary>
    public static string MetadataPathFor(string keyPath) => keyPath + SealedFileKeysetStore.FileSuffix;

    /// <summary>The blob file of generation <paramref name="generation"/> for a key file.</summary>
    public static string BlobPathFor(string keyPath, int generation) => keyPath + ".g" + generation.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <inheritdoc />
    public ValueTask<KekKeysetState?> LoadAsync(CancellationToken cancellationToken)
    {
        _onDisk.Clear();
        if (!File.Exists(_metadataPath))
        {
            return ValueTask.FromResult<KekKeysetState?>(null);
        }

        var meta = KekKeysetCodec.Decode(File.ReadAllBytes(_metadataPath), out var hasKeys);
        if (hasKeys)
        {
            throw new InvalidDataException("The KEK keyset metadata file must not hold key material.");
        }

        var entries = new List<KekKeysetEntry>(meta.Entries.Count);
        foreach (var entry in meta.Entries)
        {
            if (entry.Generation == 1)
            {
                entries.Add(entry);
                continue;
            }

            var path = _blobPath(entry.Generation);
            if (!File.Exists(path))
            {
                throw new KekMissingException($"The KEK keyset names generation {entry.Generation} but its key blob '{path}' is missing. Restore it from backup (doc 63).");
            }

            var blob = File.ReadAllBytes(path);
            try
            {
                var key = _open(blob);
                if (key.Length != KekKeyFile.KeySize)
                {
                    CryptographicOperations.ZeroMemory(key);
                    throw new InvalidDataException($"The KEK key blob for generation {entry.Generation} does not hold a 32-byte key.");
                }

                entries.Add(entry with { Key = key });
                _onDisk.Add(entry.Generation);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(blob);
            }
        }

        return ValueTask.FromResult<KekKeysetState?>(meta with { Entries = entries });
    }

    /// <inheritdoc />
    public ValueTask SaveAsync(KekKeysetState state, CancellationToken cancellationToken)
    {
        var wanted = state.Entries.Where(e => e.Generation != 1).Select(e => e.Generation).ToHashSet();
        foreach (var entry in state.Entries.Where(e => e.Generation != 1 && !_onDisk.Contains(e.Generation)))
        {
            var blob = _seal(entry.Key ?? throw new InvalidOperationException("A keyset generation has no key to store."));
            try
            {
                KekAtomicFile.Write(_blobPath(entry.Generation), blob);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(blob);
            }
        }

        // The pointer last, in one atomic rename.
        KekAtomicFile.Write(_metadataPath, KekKeysetCodec.Encode(state, includeKeys: false));
        _onDisk.UnionWith(wanted);

        foreach (var gone in _onDisk.Where(g => !wanted.Contains(g)).ToList())
        {
            KekAtomicFile.Wipe(_blobPath(gone));
            _onDisk.Remove(gone);
        }

        return ValueTask.CompletedTask;
    }
}
