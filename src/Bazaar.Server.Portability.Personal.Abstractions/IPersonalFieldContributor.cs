namespace Bazaar.Server.Portability.Personal;

/// <summary>
/// One sealed personal field as a module stores it: the field name, the per-person key it is sealed under, and the stored bytes.
/// It carries no key material and no plaintext. The field name is <c>&lt;area&gt;.&lt;column&gt;.&lt;ids&gt;</c>: ids of structure, never text.
/// </summary>
/// <param name="Field">The field name, for example <c>calendar.title.&lt;event id&gt;</c>.</param>
/// <param name="KeyId">The <c>person_key</c> key id that seals the value.</param>
/// <param name="Nonce">The stored nonce; empty when the owning module stores none.</param>
/// <param name="Ciphertext">The stored ciphertext.</param>
public sealed record ContributedEnvelope(string Field, Guid KeyId, byte[] Nonce, byte[] Ciphertext);

/// <summary>
/// A module's read side for the personal-field export (doc 14, doc 44 section 4.6). The module that owns a sealed column implements
/// this, so the export reads the data through the owner's own table knowledge and opens it through the owner's own codec. A contributor
/// is read-only: it never creates a key, never writes, and never logs a field value. Anything it cannot open fails closed.
/// </summary>
public interface IPersonalFieldContributor
{
    /// <summary>The area this contributor serves, for diagnostics (for example <c>calendar</c>).</summary>
    string Area { get; }

    /// <summary>True when <paramref name="field"/> is one of this contributor's field names. Exactly one contributor may own a field.</summary>
    bool Owns(string field);

    /// <summary>
    /// The live envelopes of a person: rows whose key id belongs to one of the person's live <c>person_key</c> rows. A row sealed
    /// under a destroyed key is not returned (the subject is a tombstone then), and another person's rows are never returned.
    /// </summary>
    Task<IReadOnlyList<ContributedEnvelope>> ReadEnvelopesAsync(Guid personId, CancellationToken ct);

    /// <summary>
    /// Opens one of this contributor's envelopes with the existing key. Returns <c>null</c> when the key is gone. Throws when the
    /// value does not verify or the cipher is unavailable.
    /// </summary>
    ValueTask<string?> DecryptAsync(Guid personId, ContributedEnvelope envelope, CancellationToken ct);
}
