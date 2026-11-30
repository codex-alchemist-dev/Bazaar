using Cdax.Annales;
using Cdax.Telemetry.Redaction;

namespace Bazaar.Server.ProgramLogs;

/// <summary>
/// Write-path secret redaction (doc 81 section 6.6). Applies the secret-shaped rules of the doc 43 rule set (<c>secret.*</c>: keys, tokens,
/// bearer headers, URL credentials, keyed assignments) to one field. Personal-data rules and the 4096-character cap are not used, so a
/// long traceback is kept whole. A rule that throws (including a match timeout) turns this field into <see cref="FailedMarker"/>; the
/// raw text is never written and the entry is never dropped.
/// </summary>
public sealed class SecretRedactionRule : IRedactionRule
{
    /// <summary>Replaces a field whose redaction failed.</summary>
    public const string FailedMarker = "<redacted:failed>";

    private static readonly RedactionRule[] _rules = [.. RedactionRules.V1.Where(rule => rule.Id.StartsWith("secret.", StringComparison.Ordinal))];

    private readonly IReadOnlyList<RedactionRule> _active;

    /// <summary>Creates the rule with the built-in secret rules.</summary>
    public SecretRedactionRule()
        : this(_rules)
    {
    }

    internal SecretRedactionRule(IReadOnlyList<RedactionRule> rules) => _active = rules;

    /// <inheritdoc/>
    public string Name => "secret-shaped";

    /// <inheritdoc/>
    public string Apply(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
#pragma warning disable CA1031 // Fail closed: any failure replaces this field, never lets the original through.
        try
        {
            var current = text;
            foreach (var rule in _active)
            {
                current = rule.Pattern.Replace(current, rule.Evaluator);
            }

            return current;
        }
        catch (Exception)
        {
            return FailedMarker;
        }
#pragma warning restore CA1031
    }
}
