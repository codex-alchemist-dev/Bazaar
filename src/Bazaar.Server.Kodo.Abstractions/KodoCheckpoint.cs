using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Cdax.Kodo.Anchoring;
using Cdax.Kodo.Journal;

namespace Bazaar.Server.Kodo;

/// <summary>
/// A checkpoint of one window of journal records (doc 46 section 6.5.2, PROPOSED): the window's first and last sequence, its time range,
/// the head hash, the hash the window links to, and a Merkle root over the window's record hashes. <see cref="Digest"/> binds all of it.
/// <see cref="Signature"/> is set only when a signer is registered; the journal key lives in the Identity Service, which is not built.
/// </summary>
public sealed record KodoCheckpoint
{
    /// <summary>Sequence of the first record in the window.</summary>
    public required long FirstSequence { get; init; }

    /// <summary>Sequence of the last record in the window, which is the journal head at the cut.</summary>
    public required long LastSequence { get; init; }

    /// <summary>When the first record was written, in UTC.</summary>
    public required DateTimeOffset FirstAt { get; init; }

    /// <summary>When the last record was written, in UTC.</summary>
    public required DateTimeOffset LastAt { get; init; }

    /// <summary>When the checkpoint was cut, in UTC.</summary>
    public required DateTimeOffset CutAt { get; init; }

    /// <summary>Hash of the record before the window (the previous checkpoint's head, or the first record's link for the first window).</summary>
    public required byte[] PreviousHead { get; init; }

    /// <summary>Hash of the last record in the window.</summary>
    public required byte[] HeadHash { get; init; }

    /// <summary>Merkle root over the record hashes of the window (the tree of 6.5.1).</summary>
    public required byte[] Root { get; init; }

    /// <summary>SHA-256 over the canonical fields, see <see cref="KodoCheckpoints.ComputeDigest"/>.</summary>
    public required byte[] Digest { get; init; }

    /// <summary>Signature over <see cref="Digest"/>, or null when unsigned.</summary>
    public byte[]? Signature { get; init; }

    /// <summary>Identifier of the key that signed, or null when unsigned.</summary>
    public string? SignerId { get; init; }

    /// <summary>Number of records in the window.</summary>
    public long RecordCount => LastSequence - FirstSequence + 1;
}

/// <summary>Signs checkpoint digests. Interface only: no key provider exists yet (doc 46 section 6.5.2). Without one, checkpoints are digest-bound and unsigned.</summary>
public interface IKodoCheckpointSigner
{
    /// <summary>Identifier of the signing key, 1 to 128 characters.</summary>
    string Id { get; }

    /// <summary>Signs the 32-byte digest. May throw; the checkpoint is then stored unsigned.</summary>
    ValueTask<byte[]> SignAsync(byte[] digest, CancellationToken cancellationToken);
}

