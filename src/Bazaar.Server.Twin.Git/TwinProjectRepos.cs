using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Twin.Git;

/// <summary>
/// Which repository holds which project (doc 25 Digital Twin sources: repo files and forge events). No document names this link, so it
/// is an operator setting (configurability rule, 2026-10-25): <c>Bazaar:Twin:ProjectRepos:&lt;slug&gt;</c> = the repository's
/// <c>owner/name</c> (GitLab: the full project path). Nothing is mapped by default, so a repository change reaches no project until the
/// operator names it. Names compare without regard to case.
/// </summary>
public sealed class TwinProjectRepos
{
    /// <summary>The configuration section that holds the map.</summary>
    public const string SectionName = "Bazaar:Twin:ProjectRepos";

    private readonly Dictionary<string, string> _slugByRepo;
    private readonly Dictionary<string, string> _repoBySlug;

    /// <summary>Builds the map from slug-to-repository pairs. Blank entries are ignored; a repository named twice keeps the first slug.</summary>
    public TwinProjectRepos(IEnumerable<KeyValuePair<string, string>> repoBySlug)
    {
        ArgumentNullException.ThrowIfNull(repoBySlug);
        _slugByRepo = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _repoBySlug = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (slug, repo) in repoBySlug)
        {
            if (string.IsNullOrWhiteSpace(slug) || string.IsNullOrWhiteSpace(repo))
            {
                continue;
            }

            var trimmed = repo.Trim();
            _repoBySlug.TryAdd(slug, trimmed);
            _slugByRepo.TryAdd(trimmed, slug);
        }
    }

    /// <summary>Reads the map from configuration.</summary>
    public static TwinProjectRepos From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new TwinProjectRepos(configuration.GetSection(SectionName).GetChildren()
            .Where(c => !string.IsNullOrWhiteSpace(c.Value))
            .Select(c => new KeyValuePair<string, string>(c.Key, c.Value!)));
    }

    /// <summary>True when no project is mapped.</summary>
    public bool IsEmpty => _repoBySlug.Count == 0;

    /// <summary>The project slug of a repository, or null when none is mapped.</summary>
    public string? SlugOf(string repoFullName) => _slugByRepo.GetValueOrDefault(repoFullName);

    /// <summary>The repository of a project slug, or null when none is mapped.</summary>
    public string? RepoOf(string slug) => _repoBySlug.GetValueOrDefault(slug);
}
