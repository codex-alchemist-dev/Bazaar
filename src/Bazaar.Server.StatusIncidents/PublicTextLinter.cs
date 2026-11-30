using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Bazaar.Server.StatusIncidents.Abstractions;

namespace Bazaar.Server.StatusIncidents;

/// <summary>
/// The public text linter (doc 77 section 5, layer 2). Matches the live deny sets (whole-term, case-insensitive, after Unicode
/// normalisation), the operator's extra deny list, and patterns for hosts, addresses, emails, URLs off the allow list, key-like strings,
/// paths, ticket ids, PR refs and principal text. A violation names the rule, never the match. Fails closed: if the deny sets cannot be
/// loaded, nothing passes.
/// </summary>
public sealed partial class PublicTextLinter(IDenySetSource denySets, IStatusOptionsProvider options) : IPublicTextLinter
{
    public const int MaxLength = 4000;

    public async ValueTask<LintResult> LintAsync(string text, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(text);
        DenySets sets;
        try
        {
            sets = await denySets.LoadAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return new LintResult(false, [new LintViolation(LintRules.DenySetUnavailable)]);
        }

        var opts = options.Current;
        var rules = new SortedSet<string>(StringComparer.Ordinal);

        if (text.Length > MaxLength)
        {
            rules.Add(LintRules.TooLong);
        }

        if (HasForbiddenChar(text))
        {
            rules.Add(LintRules.Control);
        }

        var normalized = Normalise(text);

        foreach (var (rule, terms) in sets.Terms)
        {
            if (terms.Any(t => t.Length > 0 && ContainsTerm(normalized, Normalise(t))))
            {
                rules.Add(rule);
            }
        }

        if (opts.ExtraDenylist.Any(t => t.Length > 0 && normalized.Contains(Normalise(t), StringComparison.OrdinalIgnoreCase)))
        {
            rules.Add(LintRules.ExtraDenylist);
        }

        CheckPatterns(normalized, opts, rules);
        return rules.Count == 0 ? LintResult.Ok : new LintResult(false, [.. rules.Select(r => new LintViolation(r))]);
    }

    private static void CheckPatterns(string text, StatusIncidentsOptions opts, SortedSet<string> rules)
    {
        var allowedHosts = new HashSet<string>(opts.AllowedUrlHosts.Select(h => h.ToLowerInvariant()), StringComparer.Ordinal);

        foreach (Match m in UrlPattern().Matches(text))
        {
            var host = HostOf(m.Value);
            if (host is null || !allowedHosts.Contains(host))
            {
                rules.Add(LintRules.Url);
            }
        }

        var withoutUrls = UrlPattern().Replace(text, " ");
        var withoutEmails = EmailPattern().IsMatch(withoutUrls);
        if (withoutEmails)
        {
            rules.Add(LintRules.EmailAddress);
        }

        var rest = EmailPattern().Replace(withoutUrls, " ");
        if (Ipv4Pattern().IsMatch(rest) || Ipv6Pattern().IsMatch(rest))
        {
            rules.Add(LintRules.IpAddress);
        }

        foreach (Match m in HostPattern().Matches(rest))
        {
            if (!allowedHosts.Contains(m.Value.ToLowerInvariant()))
            {
                rules.Add(LintRules.HostName);
            }
        }

        if (SecretPattern().IsMatch(text))
        {
            rules.Add(LintRules.SecretLike);
        }

        if (PathPattern().IsMatch(text))
        {
            rules.Add(LintRules.FilePath);
        }

        if (TicketPattern().IsMatch(text))
        {
            rules.Add(LintRules.TicketId);
        }

        if (PullRequestPattern().IsMatch(text))
        {
            rules.Add(LintRules.PullRequestRef);
        }

        if (GuidPattern().IsMatch(text) || PrincipalPattern().IsMatch(text))
        {
            rules.Add(LintRules.InternalId);
        }
    }

    private static string? HostOf(string url)
    {
        var candidate = url.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "http://" + url : url;
        return Uri.TryCreate(candidate, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host.ToLowerInvariant() : null;
    }

    private static bool HasForbiddenChar(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category == UnicodeCategory.Format
                || category == UnicodeCategory.PrivateUse
                || category == UnicodeCategory.OtherNotAssigned
                || (category == UnicodeCategory.Control && rune.Value is not ('\n' or '\r' or '\t')))
            {
                return true;
            }
        }

        return false;
    }

    private static string Normalise(string text) => text.Normalize(NormalizationForm.FormKC);

    /// <summary>Whole-term match: the characters around the term are not letters or digits, so "Ada" does not match "Adapter".</summary>
    private static bool ContainsTerm(string text, string term)
    {
        var from = 0;
        while (from <= text.Length - term.Length)
        {
            var index = text.IndexOf(term, from, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                return false;
            }

            var before = index == 0 || !char.IsLetterOrDigit(text[index - 1]);
            var end = index + term.Length;
            var after = end >= text.Length || !char.IsLetterOrDigit(text[end]);
            if (before && after)
            {
                return true;
            }

            from = index + 1;
        }

        return false;
    }

    [GeneratedRegex(@"(?i)(?:\b(?:https?|ftp|ssh|sftp|file|ws|wss)://|\bwww\.)[^\s<>""']+", RegexOptions.CultureInvariant)]
    private static partial Regex UrlPattern();

    [GeneratedRegex(@"(?i)[a-z0-9._%+\-]+@[a-z0-9\-]+(?:\.[a-z0-9\-]+)*", RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"\b(?:\d{1,3}\.){3}\d{1,3}\b", RegexOptions.CultureInvariant)]
    private static partial Regex Ipv4Pattern();

    [GeneratedRegex(@"(?i)(?:\b(?:[0-9a-f]{1,4}:){7}[0-9a-f]{1,4}\b|(?<![0-9a-f:])(?:(?:[0-9a-f]{1,4}:){1,7}|:):(?:[0-9a-f]{1,4}(?::[0-9a-f]{1,4}){0,6})?(?![0-9a-f:]))", RegexOptions.CultureInvariant)]
    private static partial Regex Ipv6Pattern();

    [GeneratedRegex(@"(?i)\b(?:[a-z0-9](?:[a-z0-9\-]*[a-z0-9])?\.)+[a-z]{2,24}\b", RegexOptions.CultureInvariant)]
    private static partial Regex HostPattern();

    [GeneratedRegex(@"(?i)(?:\bgh[pousr]_[a-z0-9]{16,}|\bsk-[a-z0-9_\-]{16,}|\bAKIA[0-9A-Z]{16}\b|\bxox[baprs]-[a-z0-9\-]{10,}|\beyJ[a-z0-9_\-]{10,}\.[a-z0-9_\-]{10,}|-----BEGIN [A-Z ]*KEY|\b[a-z0-9+/_\-]{32,}={0,2}(?![a-z0-9+/_\-]))", RegexOptions.CultureInvariant)]
    private static partial Regex SecretPattern();

    [GeneratedRegex(@"(?:\b[A-Za-z]:\\|\\\\[\w.\-]+\\|(?<![\w/])~/|(?<![\w/:.])/(?:[\w.~\-]+/)+[\w.~\-]*)", RegexOptions.CultureInvariant)]
    private static partial Regex PathPattern();

    [GeneratedRegex(@"(?i)\bTKT-[0-9A-Z]{4,}", RegexOptions.CultureInvariant)]
    private static partial Regex TicketPattern();

    [GeneratedRegex(@"(?i)(?:\b[\w.\-]+/[\w.\-]+#\d+\b|(?<![\w&])#\d{1,7}\b|\b(?:pr|pull request|merge request|issue)\s*#?\d+\b)", RegexOptions.CultureInvariant)]
    private static partial Regex PullRequestPattern();

    [GeneratedRegex(@"(?i)\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b", RegexOptions.CultureInvariant)]
    private static partial Regex GuidPattern();

    [GeneratedRegex(@"(?i)\b(?:agent|user|service|system):[a-z0-9_.\-]{1,128}", RegexOptions.CultureInvariant)]
    private static partial Regex PrincipalPattern();
}

/// <summary>The default deny-set source: nothing is bound, so the linter fails closed until the host binds the live registries.</summary>
public sealed class FailClosedDenySetSource : IDenySetSource
{
    public ValueTask<DenySets> LoadAsync(CancellationToken ct) =>
        throw new InvalidOperationException("No deny-set source is bound; public text cannot be linted, so nothing may be published.");
}

/// <summary>A fixed deny-set source for tests and for operators who configure plain term lists.</summary>
public sealed class StaticDenySetSource(IReadOnlyDictionary<string, IReadOnlyList<string>> terms) : IDenySetSource
{
    public ValueTask<DenySets> LoadAsync(CancellationToken ct) => ValueTask.FromResult(new DenySets(terms));
}
