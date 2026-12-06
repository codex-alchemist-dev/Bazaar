namespace Bazaar.Server.Twin;

/// <summary>
/// Package versions from the project's central package file (<c>Directory.Packages.props</c>), through <see cref="ITwinRepoFileSource"/>.
/// With no source installed, or no such file, it yields nothing. A malformed file throws, so the builder records a gap and keeps old facts.
/// </summary>
public sealed class RepoDependencyFactProducer(TwinFactExtractor extractor, ITwinRepoFileSource? files = null) : ITwinFactProducer
{
    /// <summary>The repo path of the central package file.</summary>
    public const string PackagePropsPath = "Directory.Packages.props";

    /// <inheritdoc />
    public string Name => "repo-dependencies";

    /// <inheritdoc />
    public async Task<IReadOnlyList<TwinFactEntry>> ProduceAsync(string projectId, CancellationToken ct)
    {
        if (files is null || await files.ReadAsync(projectId, PackagePropsPath, ct).ConfigureAwait(false) is not { } file)
        {
            return [];
        }

        return extractor.ExtractDependencies(projectId, PackagePropsPath, file.Commit, file.Text);
    }
}

/// <summary>Pull request states from the forge's events, through <see cref="ITwinPullRequestEventSource"/>. Yields nothing without a source.</summary>
public sealed class PullRequestStateFactProducer(TwinFactExtractor extractor, ITwinPullRequestEventSource? events = null) : ITwinFactProducer
{
    /// <inheritdoc />
    public string Name => "forge-pull-requests";

    /// <inheritdoc />
    public async Task<IReadOnlyList<TwinFactEntry>> ProduceAsync(string projectId, CancellationToken ct) =>
        events is null ? [] : extractor.ExtractPullRequestStates(projectId, await events.ListAsync(projectId, ct).ConfigureAwait(false));
}

/// <summary>CI results from the forge's completed runs, through <see cref="ITwinCiRunSource"/>. Yields nothing without a source.</summary>
public sealed class CiRunFactProducer(TwinFactExtractor extractor, ITwinCiRunSource? runs = null) : ITwinFactProducer
{
    /// <inheritdoc />
    public string Name => "ci-runs";

    /// <inheritdoc />
    public async Task<IReadOnlyList<TwinFactEntry>> ProduceAsync(string projectId, CancellationToken ct) =>
        runs is null ? [] : extractor.ExtractCiRuns(projectId, await runs.ListAsync(projectId, ct).ConfigureAwait(false));
}
