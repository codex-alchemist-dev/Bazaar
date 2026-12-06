using System.Collections.Concurrent;
using Bazaar.Server.Git;
using Bazaar.Server.GitSolarSystem.Abstractions;

namespace Bazaar.Server.GitSolarSystem;

/// <summary>
/// The real <see cref="IGitSolarHistorySource"/>: it reads refs and commits through <see cref="IGitHistoryReader"/> (doc 52), so the
/// module never touches git itself. A repository the reader does not know answers null (the route returns 404).
/// Walking history is the slow part on a big repository (an 8,194-commit repo took 22 to 39 s per request), so a branch whose
/// tip an earlier walk already reached is not walked again, and the result is kept per repository until a branch tip moves.
/// </summary>
public sealed class HistoryReaderSolarSource(IGitHistoryReader reader, IGitSolarSettings settings) : IGitSolarHistorySource
{
    private const string _agentPrefix = "agent/";
    private const int _maxCachedRepositories = 16;
    private static readonly string[] _defaultBranchCandidates = ["main", "master", "trunk", "develop"];
    private readonly ConcurrentDictionary<string, (string Fingerprint, GitSolarHistory History)> _cache = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public async Task<GitSolarHistory?> ReadAsync(string provider, string owner, string repo, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(repo);

        var repoRef = new RepoRef(provider, $"{owner}/{repo}");
        IReadOnlyList<GitRefInfo> refs;
        try
        {
            refs = await reader.ListRefsAsync(repoRef, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or KeyNotFoundException or ArgumentException)
        {
            return null;
        }

        var branches = refs.Where(r => r.Kind == "branch").ToArray();
        if (branches.Length == 0)
        {
            return new GitSolarHistory(string.Empty, [], []);
        }

        var defaultBranch = _defaultBranchCandidates.FirstOrDefault(c => branches.Any(b => b.Name == c))
            ?? branches.OrderBy(b => b.Name, StringComparer.Ordinal).First().Name;

        // The walk is a pure function of the branch tips and the cap, so unchanged tips reuse the last result.
        var limit = settings.MaxCommits;
        var cacheKey = repoRef.FullName + "@" + provider;
        var fingerprint = limit.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + string.Join(
            ";",
            branches.OrderBy(b => b.Name, StringComparer.Ordinal).Select(b => b.Name + "=" + b.TipSha));
        if (_cache.TryGetValue(cacheKey, out var cached) && string.Equals(cached.Fingerprint, fingerprint, StringComparison.Ordinal))
        {
            return cached.History;
        }

        // Walk from every tip, newest first, and keep each commit once. The commit cap applies to the union.
        var bySha = new Dictionary<string, GitSolarHistoryCommit>(StringComparer.Ordinal);
        foreach (var branch in branches.OrderBy(b => b.Name == defaultBranch ? 0 : 1).ThenBy(b => b.Name, StringComparer.Ordinal))
        {
            // A tip an earlier walk reached has its whole history in the set already: no second walk.
            if (bySha.ContainsKey(branch.TipSha))
            {
                continue;
            }

            var commits = await reader.ReadHistoryAsync(repoRef, branch.TipSha, limit, ct).ConfigureAwait(false);
            foreach (var commit in commits)
            {
                bySha.TryAdd(commit.Sha, new GitSolarHistoryCommit(commit.Sha, commit.ParentShas, commit.CommittedAt, commit.Subject));
            }
        }

        var solarRefs = branches
            .Select(b => new GitSolarRef(b.Name, b.TipSha, b.Name.StartsWith(_agentPrefix, StringComparison.Ordinal)))
            .ToArray();
        var history = new GitSolarHistory(defaultBranch, solarRefs, bySha.Values.ToArray());
        if (_cache.Count >= _maxCachedRepositories)
        {
            _cache.Clear();
        }

        _cache[cacheKey] = (fingerprint, history);
        return history;
    }
}
