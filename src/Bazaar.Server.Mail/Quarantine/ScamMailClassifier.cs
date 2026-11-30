using System.Collections.Immutable;

namespace Bazaar.Server.Mail.Quarantine;

/// <summary>
/// A pure, documented heuristic that flags scam mail from the subject and the text body (doc 22, "Quarantine and reporting";
/// doc 15, quarantine trigger "scam mail"). No I/O, no state, no setting: quarantining scam mail is a floor, not a choice, and
/// it holds whether or not the optional scam-baiting protocol is on.
/// </summary>
/// <remarks>
/// Each signal is a phrase with a weight. A strong signal (2) is phrasing that real mail almost never uses: advance-fee,
/// lottery and inheritance pitches, and requests for a password. A weak signal (1) is a request that legitimate mail also
/// makes: money movement, gift cards, account checks. A message is suspected at a total weight of <see cref="Threshold"/> or
/// more, counting each phrase once, so one weak phrase such as "wire transfer" in an invoice reminder does not hold the
/// message. The classifier errs towards holding: a held message costs the owner one look, a delivered scam costs more.
/// </remarks>
public static class ScamMailClassifier
{
    /// <summary>The total signal weight at which a message is suspected.</summary>
    public const int Threshold = 2;

    private const int _strong = 2;
    private const int _weak = 1;

    private static readonly ImmutableArray<(string Phrase, int Weight)> _signals =
    [
        // Advance-fee, lottery and inheritance pitches.
        ("next of kin", _strong),
        ("unclaimed funds", _strong),
        ("unclaimed inheritance", _strong),
        ("dear beneficiary", _strong),
        ("late husband", _strong),
        ("lottery winner", _strong),
        ("you have won", _strong),
        ("claim your prize", _strong),
        ("winning notification", _strong),
        ("million united states dollars", _strong),
        ("million us dollars", _strong),
        ("percent of the funds", _strong),
        ("% of the funds", _strong),
        ("transfer the funds", _strong),
        ("confidential business proposal", _strong),
        ("urgent and confidential", _strong),
        ("diplomatic courier", _strong),
        ("business proposal", _weak),
        ("strictly confidential", _weak),
        ("central bank of", _weak),
        ("processing fee", _weak),
        ("release fee", _weak),
        ("clearance fee", _weak),
        ("god bless", _weak),
        ("kindly reply", _weak),
        ("dear friend", _weak),

        // Credential and money requests.
        ("verify your password", _strong),
        ("confirm your password", _strong),
        ("send your password", _strong),
        ("pay in bitcoin", _strong),
        ("send bitcoin", _strong),
        ("your login credentials", _weak),
        ("verify your account", _weak),
        ("account will be suspended", _weak),
        ("social security number", _weak),
        ("bank account details", _weak),
        ("wire transfer", _weak),
        ("western union", _weak),
        ("moneygram", _weak),
        ("gift card", _weak),
    ];

    /// <summary>True when the subject and body together reach <see cref="Threshold"/>. Null or empty text never matches.</summary>
    public static bool IsScamSuspected(string? subject, string? textBody) => Score(subject, textBody) >= Threshold;

    /// <summary>The total weight of the distinct phrases found in the subject and body, compared without case.</summary>
    public static int Score(string? subject, string? textBody)
    {
        if (string.IsNullOrWhiteSpace(subject) && string.IsNullOrWhiteSpace(textBody))
        {
            return 0;
        }

        var haystack = Normalise(subject) + "\n" + Normalise(textBody);
        var score = 0;
        foreach (var (phrase, weight) in _signals)
        {
            if (haystack.Contains(phrase, StringComparison.Ordinal))
            {
                score += weight;
            }
        }

        return score;
    }

    /// <summary>Lowercases and collapses whitespace runs, so a phrase broken across lines still matches.</summary>
    private static string Normalise(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var chars = new List<char>(text.Length);
        var space = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                space = chars.Count > 0;
                continue;
            }

            if (space)
            {
                chars.Add(' ');
                space = false;
            }

            chars.Add(char.ToLowerInvariant(c));
        }

        return new string([.. chars]);
    }
}
