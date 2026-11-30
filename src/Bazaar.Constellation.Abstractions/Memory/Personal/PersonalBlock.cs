namespace Bazaar.Server.Constellation.Memory.Personal;

/// <summary>
/// One encrypted personal span of a memory note (docs/design/08-memory-system.md section 9, C01): the person it names, the key that
/// sealed it, the nonce, and the ciphertext followed by its 16-byte tag.
/// </summary>
/// <param name="Subject">The person the span names (a human or agent id).</param>
/// <param name="KeyId">The <c>person_key</c> data key id.</param>
/// <param name="Nonce">The 12-byte AES-GCM nonce.</param>
/// <param name="Ciphertext">Ciphertext then tag.</param>
public sealed record PersonalBlock(Guid Subject, Guid KeyId, byte[] Nonce, byte[] Ciphertext);

/// <summary>
/// Seals and opens personal spans under the subject's per-person key. Fails closed: without a key it throws and never stores or
/// returns plaintext it should not.
/// </summary>
public interface IMemoryPersonalCipher
{
    /// <summary>Seals <paramref name="plaintext"/> for <paramref name="subject"/>; <paramref name="noteId"/> is bound into the associated data.</summary>
    ValueTask<PersonalBlock> SealAsync(Guid subject, string plaintext, string noteId, CancellationToken cancellationToken);

    /// <summary>Opens a block. Returns <c>null</c> when the subject's key was destroyed (erasure). Throws when the block fails authentication.</summary>
    ValueTask<string?> OpenAsync(PersonalBlock block, string noteId, CancellationToken cancellationToken);
}

/// <summary>The per-person key table (doc 04, <c>person_key</c>) as the memory cipher needs it. Implemented by a provider.</summary>
public interface IMemoryPersonKeys
{
    /// <summary>The subject's live data key, created when none exists.</summary>
    ValueTask<(Guid KeyId, byte[] Key)> GetOrCreateActiveAsync(Guid subject, CancellationToken cancellationToken);

    /// <summary>The data key with this id, or <c>null</c> when it was destroyed or never existed.</summary>
    ValueTask<byte[]?> GetAsync(Guid keyId, CancellationToken cancellationToken);
}

/// <summary>A write body had a malformed personal tag, or tags were present with no cipher to seal them.</summary>
public sealed class PersonalTagException : Exception
{
    /// <summary>Creates the exception.</summary>
    public PersonalTagException(string message)
        : base(message)
    {
    }
}
