namespace Bazaar.Server.Twin;

/// <summary>The already-loaded sources of one project's Twin rebuild. A source that is null or empty contributes no facts.</summary>
/// <param name="PackagePropsPath">The repo path of the central package file, such as <c>Directory.Packages.props</c>.</param>
/// <param name="PackagePropsCommit">The commit the package file was read at.</param>
/// <param name="PackagePropsXml">The package file text, or null when the project has none.</param>
/// <param name="PullRequestEvents">The forge's pull request events.</param>
/// <param name="CiRuns">The completed CI runs.</param>
public sealed record TwinRebuildSources(
    string? PackagePropsPath,
    string? PackagePropsCommit,
    string? PackagePropsXml,
    IReadOnlyList<PullRequestEventFact> PullRequestEvents,
    IReadOnlyList<TwinCiRun> CiRuns);

/// <summary>
/// Runs the deterministic extractors over a project's loaded sources and stores the result as a full rebuild through
/// <see cref="ITwinFactStore.ReplaceProjectAsync"/> (doc 25 Digital Twin, work package 3). This is how the Twin pane gets its facts.
/// </summary>
/// <param name="extractor">The extractor.</param>
/// <param name="store">The fact index.</param>
public sealed class TwinFactRebuilder(TwinFactExtractor extractor, ITwinFactStore store)
{
    /// <summary>
    /// Replaces the project's facts with the ones the sources give. Malformed package XML throws <see cref="System.Xml.XmlException"/>
    /// before anything is written, so the old facts stay and the caller records a gap.
    /// </summary>
    /// <returns>The number of facts stored.</returns>
    public async Task<int> RebuildAsync(string projectId, TwinRebuildSources sources, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(sources);

        var facts = new List<TwinFactEntry>();
        if (sources.PackagePropsXml is not null && sources.PackagePropsPath is not null && sources.PackagePropsCommit is not null)
        {
            facts.AddRange(extractor.ExtractDependencies(projectId, sources.PackagePropsPath, sources.PackagePropsCommit, sources.PackagePropsXml));
        }

        facts.AddRange(extractor.ExtractPullRequestStates(projectId, sources.PullRequestEvents));
        facts.AddRange(extractor.ExtractCiRuns(projectId, sources.CiRuns));

        await store.ReplaceProjectAsync(projectId, facts, ct);
        return facts.Count;
    }
}
