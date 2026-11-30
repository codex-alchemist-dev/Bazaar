using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Security.Audit;
using Cdax.Kodo.Anchoring;

namespace Bazaar.Server.Portability;

/// <summary>
/// One audit row as exported (doc 48 section 5.2). Mirrors the server's <c>AuditRecord</c>. <see cref="Payload"/> is the
/// stored text, so encrypted personal fields stay ciphertext; the row hash covers it as stored (doc 48 section 5.5).
/// <see cref="HashFormat"/> names the encoding of <see cref="Hash"/> (see <see cref="AuditHashFormat"/>); it defaults to the
/// legacy one, which is what a row exported before the audit log moved onto Cdax.Tabula carries. Only format 2 hashes
/// <see cref="OnBehalfOf"/>.
/// </summary>
public sealed record AuditRow(
    long Seq,
    DateTimeOffset Ts,
    string Actor,
    string Kind,
    string Payload,
    byte[] PrevHash,
    byte[] Hash,
    string? OnBehalfOf = null,
    int HashFormat = AuditHashFormat.Legacy)
{
    /// <summary>Maps a row of the live audit log to an export row, carrying <c>on_behalf_of</c> and <c>hash_format</c>.</summary>
    public static AuditRow From(AuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new AuditRow(record.Seq, record.Ts, record.Actor, record.Kind, record.Payload, record.PrevHash, record.Hash, record.OnBehalfOf, record.HashFormat);
    }

    /// <summary>The same row as an <see cref="AuditRecord"/>, the shape <see cref="AuditChain"/> verifies.</summary>
    public AuditRecord ToRecord() => new(Seq, Ts, Actor, Kind, Payload, PrevHash, Hash, OnBehalfOf, HashFormat);
}

/// <summary>
/// A checkpoint exactly as stored, including its signature (doc 48 section 5.2). The exporter never re-signs one.
/// <see cref="Signature"/> is over <see cref="AuditHashing.CheckpointSignedBytes"/>.
/// </summary>
public sealed record AuditCheckpointRecord(
    long FirstSeq,
    long LastSeq,
    long RowCount,
    byte[] ChainHeadHash,
    byte[] MerkleRoot,
    DateTimeOffset CreatedAt,
    string KeyId,
    byte[] Signature)
{
    /// <summary>Stable id used in proof files and file names: <c>first-last</c>.</summary>
    public string Id => FirstSeq.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-"
        + LastSeq.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// Narrow read side of the live audit chain for the exporter. The host implements it over the audit tables (its
/// <c>audit_log</c> and <c>audit_checkpoint</c> readers). It is read-only: the exporter never writes the live chain.
/// </summary>
public interface IAuditLogReadSource
{
    /// <summary>
    /// Checkpoints in order. With <paramref name="fromLastSeq"/> set, the first one returned is the checkpoint whose
    /// <c>LastSeq</c> equals it and the rest follow; with null, all of them from the first. An unknown start yields nothing.
    /// </summary>
    IAsyncEnumerable<AuditCheckpointRecord> ReadCheckpointsAsync(long? fromLastSeq, CancellationToken ct);

    /// <summary>The checkpoint whose range covers <paramref name="seq"/>, or null when the row is not yet checkpointed.</summary>
    Task<AuditCheckpointRecord?> ReadCheckpointCoveringAsync(long seq, CancellationToken ct);

    /// <summary>Rows in sequence order from <paramref name="fromSeq"/> through <paramref name="toSeq"/> (null: through the head).</summary>
    IAsyncEnumerable<AuditRow> ReadRowsAsync(long fromSeq, long? toSeq, CancellationToken ct);
}

/// <summary>
/// Verifies a checkpoint signature with the audit signing key's public half, so verification needs no network and no
/// instance. The algorithm belongs to the host's key; this contract only passes bytes through.
/// </summary>
public interface IAuditSignatureVerifier
{
    /// <summary>True when <paramref name="signature"/> is a valid signature over <paramref name="signedBytes"/>.</summary>
    bool Verify(ReadOnlySpan<byte> signedBytes, ReadOnlySpan<byte> signature);
}

/// <summary>
/// Row hashing delegates to <see cref="AuditChain"/> (Cdax.Tabula, doc 48 section 5.5a); this class holds no hash-chain code of
/// its own. The checkpoint signed-bytes layout is mirrored from the server's <c>AuditCheckpoint.SignedBytes</c> so an export
/// verifies offline. Pinned by test vectors.
/// </summary>
public static class AuditHashing
{
    /// <summary>SHA-256 output size; every hash and Merkle root has this length.</summary>
    public const int HashSize = SHA256.HashSizeInBytes;

    /// <summary>Format tag at the start of a checkpoint's signed bytes.</summary>
    public const string CheckpointDomain = "bazaar.audit.checkpoint.v1";

    /// <summary><c>prev_hash</c> of the first row of a chain: 32 zero bytes.</summary>
    public static byte[] GenesisHash() => AuditChain.GenesisHash;

    /// <summary>True when <paramref name="format"/> is an encoding <see cref="AuditChain"/> can verify.</summary>
    public static bool IsKnownHashFormat(int format) => format is AuditHashFormat.Legacy or AuditHashFormat.Tabula;

    /// <summary>The legacy (format 1) hash of the given fields, computed by <see cref="AuditChain"/>.</summary>
    public static byte[] ComputeRowHash(long seq, DateTimeOffset ts, string actor, string kind, string payload, byte[] prevHash) =>
        ComputeRowHash(seq, ts, actor, kind, payload, prevHash, null, AuditHashFormat.Legacy);

    /// <summary>The hash of the given fields in the encoding <paramref name="hashFormat"/> names, computed by <see cref="AuditChain"/>.</summary>
    public static byte[] ComputeRowHash(
        long seq, DateTimeOffset ts, string actor, string kind, string payload, byte[] prevHash, string? onBehalfOf, int hashFormat)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(prevHash);
        return AuditChain.ComputeHash(new AuditRecord(seq, ts, actor, kind, payload, prevHash, [], onBehalfOf, hashFormat));
    }

    /// <summary>Row hash recomputed from the row's own fields, in the encoding its <see cref="AuditRow.HashFormat"/> names.</summary>
    public static byte[] ComputeRowHash(AuditRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return AuditChain.ComputeHash(row.ToRecord());
    }

    /// <summary>
    /// True when the row's hash is well-formed and matches its fields. A row with an unknown hash format or a hash of the
    /// wrong length is false, never an exception.
    /// </summary>
    public static bool RowHashMatches(AuditRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Actor is not null && row.Kind is not null && row.Payload is not null
            && row.PrevHash is { Length: HashSize } && row.Hash is { Length: HashSize }
            && IsKnownHashFormat(row.HashFormat)
            && HashesEqual(ComputeRowHash(row), row.Hash);
    }

    /// <summary>
    /// The bytes the audit key signs: length-prefixed domain tag, big-endian first seq, last seq and row count, the
    /// length-prefixed chain head and Merkle root, and the UTC ticks of the creation time.
    /// </summary>
    public static byte[] CheckpointSignedBytes(
        long firstSeq, long lastSeq, long rowCount, byte[] chainHeadHash, byte[] merkleRoot, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(chainHeadHash);
        ArgumentNullException.ThrowIfNull(merkleRoot);

        using var stream = new MemoryStream();
        Span<byte> number = stackalloc byte[8];
        WriteField(stream, Encoding.UTF8.GetBytes(CheckpointDomain));
        BinaryPrimitives.WriteInt64BigEndian(number, firstSeq);
        stream.Write(number);
        BinaryPrimitives.WriteInt64BigEndian(number, lastSeq);
        stream.Write(number);
        BinaryPrimitives.WriteInt64BigEndian(number, rowCount);
        stream.Write(number);
        WriteField(stream, chainHeadHash);
        WriteField(stream, merkleRoot);
        BinaryPrimitives.WriteInt64BigEndian(number, createdAt.ToUniversalTime().UtcTicks);
        stream.Write(number);
        return stream.ToArray();
    }

    /// <summary>Signed bytes of a stored checkpoint.</summary>
    public static byte[] CheckpointSignedBytes(AuditCheckpointRecord checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        return CheckpointSignedBytes(
            checkpoint.FirstSeq, checkpoint.LastSeq, checkpoint.RowCount, checkpoint.ChainHeadHash, checkpoint.MerkleRoot, checkpoint.CreatedAt);
    }

    /// <summary>Constant-time equality for hashes. Different lengths are unequal.</summary>
    public static bool HashesEqual(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right) =>
        left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);

    private static void WriteField(MemoryStream stream, byte[] value)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, value.Length);
        stream.Write(length);
        stream.Write(value);
    }
}

/// <summary>
/// Thin wrapper over the one Merkle implementation, <see cref="MerkleTree"/> and <see cref="MerkleVerifier"/> in
/// Cdax.Kodo.Contracts (doc 81, doc 85, doc 48 section 5.3). No tree or hash code lives here.
/// </summary>
public static class AuditMerkle
{
    /// <summary>Merkle root over the row hashes, in row order (SHA256 of nothing for an empty list).</summary>
    public static byte[] ComputeRoot(IReadOnlyList<byte[]> rowHashes)
    {
        ArgumentNullException.ThrowIfNull(rowHashes);
        return new MerkleTree(rowHashes).Root();
    }

    /// <summary>Sibling hashes from the leaf level up for the leaf at <paramref name="index"/>.</summary>
    public static IReadOnlyList<byte[]> BuildPath(IReadOnlyList<byte[]> rowHashes, int index)
    {
        ArgumentNullException.ThrowIfNull(rowHashes);
        if (index < 0 || index >= rowHashes.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "Leaf index is outside the tree.");
        }

        return new MerkleTree(rowHashes).InclusionProof(index, rowHashes.Count).Path;
    }

    /// <summary>
    /// Checks that <paramref name="rowHash"/> is leaf <paramref name="index"/> of a tree of <paramref name="treeSize"/>
    /// leaves with root <paramref name="root"/>, given the sibling path. Returns false for malformed input (wrong hash
    /// length, index outside the tree, path too short or too long); never throws on bad data.
    /// </summary>
    public static bool VerifyPath(ReadOnlySpan<byte> rowHash, long index, long treeSize, IReadOnlyList<byte[]> siblings, ReadOnlySpan<byte> root) =>
        siblings is not null
        && MerkleVerifier.VerifyInclusion(rowHash, new MerkleInclusionProof(index, treeSize, siblings), root);
}
