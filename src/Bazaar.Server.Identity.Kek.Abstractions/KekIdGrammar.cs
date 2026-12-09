using System.Globalization;

namespace Bazaar.Server.Identity.Kek;

/// <summary>
/// The grammar of a versioned KEK id (doc 14, "Versioned KEK ids, rotation within one kind", PROPOSED): <c>&lt;kind&gt;-kek-v&lt;format&gt;</c> is generation 1 and is
/// every id written before generations existed; <c>&lt;kind&gt;-kek-v&lt;format&gt;.g&lt;N&gt;</c> is generation N for N of 2 or more with no leading zero. An id with no
/// <c>.g</c> suffix is generation 1, so an explicit <c>.g1</c> is not valid (one spelling per generation). The base id (kind and format) is the same
/// for every generation of one provider.
/// </summary>
public static class KekIdGrammar
{
    private const string _marker = "-kek-v";
    private const string _generationMarker = ".g";

    /// <summary>The id of generation <paramref name="generation"/> of <paramref name="baseId"/>: the base id itself for generation 1.</summary>
    /// <exception cref="ArgumentException"><paramref name="baseId"/> is not a valid base id.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="generation"/> is below 1.</exception>
    public static string Format(string baseId, int generation)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(generation, 1);
        if (!TryParse(baseId, out var parsedBase, out var parsedGeneration) || parsedGeneration != 1 || parsedBase != baseId)
        {
            throw new ArgumentException($"'{baseId}' is not a base KEK id of the form <kind>-kek-v<format>.", nameof(baseId));
        }

        return generation == 1 ? baseId : baseId + _generationMarker + generation.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Splits <paramref name="id"/> into its base id and generation. False for anything outside the grammar: no <c>-kek-v</c>, an empty kind, a format that is
    /// not a positive number without a leading zero, <c>.g1</c>, a generation with a leading zero, a non-digit, or a number that does not fit an int.
    /// </summary>
    public static bool TryParse(string? id, out string baseId, out int generation)
    {
        baseId = string.Empty;
        generation = 0;
        if (string.IsNullOrEmpty(id))
        {
            return false;
        }

        var cut = id.IndexOf(_generationMarker, StringComparison.Ordinal);
        var basePart = cut < 0 ? id : id[..cut];
        var at = basePart.IndexOf(_marker, StringComparison.Ordinal);
        if (at <= 0 || !IsKind(basePart.AsSpan(0, at)) || !IsNumber(basePart.AsSpan(at + _marker.Length), out _))
        {
            return false;
        }

        if (cut < 0)
        {
            baseId = basePart;
            generation = 1;
            return true;
        }

        if (!IsNumber(id.AsSpan(cut + _generationMarker.Length), out var number) || number < 2)
        {
            return false;
        }

        baseId = basePart;
        generation = number;
        return true;
    }

    /// <summary>The generation <paramref name="id"/> names, 1 for an id with no suffix. False when the id is outside the grammar.</summary>
    public static bool TryGetGeneration(string? id, out int generation) => TryParse(id, out _, out generation);

    private static bool IsKind(ReadOnlySpan<char> kind)
    {
        foreach (var c in kind)
        {
            if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9')))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsNumber(ReadOnlySpan<char> digits, out int value)
    {
        value = 0;
        if (digits.IsEmpty || digits[0] == '0')
        {
            return false;
        }

        foreach (var c in digits)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }

        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}
