using System.Globalization;

namespace Bazaar.Server.Portability.Personal;

/// <summary>
/// An <see cref="IPersonalFieldSource"/> that adds every module's <see cref="IPersonalFieldContributor"/> envelopes to the base source
/// (subjects and GC bodies). Subjects come from the base source only. Fail closed: a contributor error fails the read, and two
/// envelopes with one field name are refused, so an export is never silently partial.
/// </summary>
public sealed class CompositePersonalFieldSource(IPersonalFieldSource inner, IEnumerable<IPersonalFieldContributor> contributors) : IPersonalFieldSource
{
    private readonly IPersonalFieldContributor[] _contributors = [.. contributors];

    /// <inheritdoc />
    public Task<IReadOnlyList<PersonalSubjectState>> ListSubjectsAsync(CancellationToken ct) => inner.ListSubjectsAsync(ct);

    /// <inheritdoc />
    public async Task<IReadOnlyList<PersonalEnvelope>> ReadEnvelopesAsync(string subjectId, CancellationToken ct)
    {
        if (!Guid.TryParseExact(subjectId, "N", out var personId))
            throw new ArgumentException("The subject id is not a person id.", nameof(subjectId));

        var result = new List<PersonalEnvelope>(await inner.ReadEnvelopesAsync(subjectId, ct).ConfigureAwait(false));
        var seen = new HashSet<string>(result.Select(e => e.Field), StringComparer.Ordinal);
        foreach (var contributor in _contributors)
        {
            foreach (var e in await contributor.ReadEnvelopesAsync(personId, ct).ConfigureAwait(false))
            {
                if (!contributor.Owns(e.Field))
                    throw new InvalidOperationException($"The {contributor.Area} contributor returned a field it does not own.");
                if (!seen.Add(e.Field))
                    throw new InvalidOperationException($"The personal field '{e.Field}' was read twice.");
                result.Add(new PersonalEnvelope(e.Field, e.KeyId.ToString("D", CultureInfo.InvariantCulture), e.Nonce, e.Ciphertext));
            }
        }

        return result;
    }
}

/// <summary>
/// An <see cref="IPersonalFieldDecryptor"/> that routes a contributed field to the contributor that owns it and every other field to
/// the base decryptor (GC bodies). It only opens. Several owners of one field are ambiguous and throw; a field nobody owns goes to the base
/// decryptor.
/// </summary>
public sealed class ContributorPersonalFieldDecryptor(IPersonalFieldDecryptor inner, IEnumerable<IPersonalFieldContributor> contributors) : IPersonalFieldDecryptor
{
    private readonly IPersonalFieldContributor[] _contributors = [.. contributors];

    /// <inheritdoc />
    public async Task<string?> DecryptAsync(string subjectId, PersonalEnvelope envelope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var owners = _contributors.Where(c => c.Owns(envelope.Field)).ToArray();
        if (owners.Length == 0)
            return await inner.DecryptAsync(subjectId, envelope, ct).ConfigureAwait(false);
        if (owners.Length > 1)
            throw new InvalidOperationException("More than one contributor owns the same personal field.");
        if (!Guid.TryParseExact(subjectId, "N", out var personId) || !Guid.TryParse(envelope.KeyId, CultureInfo.InvariantCulture, out var keyId))
            return null;
        return await owners[0].DecryptAsync(personId, new ContributedEnvelope(envelope.Field, keyId, envelope.Nonce, envelope.Ciphertext), ct).ConfigureAwait(false);
    }
}
