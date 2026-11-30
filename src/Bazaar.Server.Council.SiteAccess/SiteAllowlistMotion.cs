namespace Bazaar.Server.Council.SiteAccess;

/// <summary>The <c>site_allowlist</c> motion's subject convention (docs/design/10-council-and-voting.md, site allowlist motion).</summary>
public static class SiteAllowlistMotion
{
    /// <summary>The prefix of a site motion's <c>subject_ref</c>.</summary>
    public const string SubjectPrefix = "site:";

    /// <summary>Builds the subject for a registrable domain: lower case, trimmed.</summary>
    public static string SubjectFor(string domain)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        return SubjectPrefix + domain.Trim().ToLowerInvariant();
    }

    /// <summary>Reads the domain from a subject, or null when the subject is not a site subject.</summary>
    public static string? DomainOf(string subjectRef)
    {
        if (subjectRef is null || !subjectRef.StartsWith(SubjectPrefix, StringComparison.Ordinal) || subjectRef.Length == SubjectPrefix.Length)
        {
            return null;
        }

        return subjectRef[SubjectPrefix.Length..];
    }
}
