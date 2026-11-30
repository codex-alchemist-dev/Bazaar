using System.Reflection;
using Bazaar.Server.Git;
using Bazaar.Server.Twin;
using Bazaar.Server.Twin.Git;

namespace Bazaar.Server.Twin.Git.Tests;

public sealed class TwinGitSourcesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly RepoRef _repo = new("github", "Acme/Alpha");

    private sealed class Directory(params GitRepositoryInfo[] repos) : IGitRepositoryDirectory
    {
        public Task<GitRepositoryInfo?> FindAsync(string repositoryId, CancellationToken cancellationToken) =>
            Task.FromResult(repos.FirstOrDefault(r => r.RepositoryId == repositoryId));

        public Task<IReadOnlyList<GitRepositoryInfo>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<GitRepositoryInfo>>(repos);
    }

    private static GitRepositoryInfo Info(string clone = "/clones/alpha") => new("r1", _repo, clone, null, null);

    private static TwinProjectRepos Mapped() => new([new("alpha", "acme/alpha")]);

    /// <summary>A forge or git provider that answers only the calls a test names; any other call throws.</summary>
    // DispatchProxy builds a subclass at run time, so the type cannot be sealed.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1852:Seal internal types", Justification = "DispatchProxy subclasses it.")]
    private class Stub : DispatchProxy
    {
        public Dictionary<string, Func<object?[], object?>> Handlers { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            Handlers.TryGetValue(targetMethod!.Name, out var handler) ? handler(args ?? []) : throw new NotSupportedException(targetMethod.Name);
    }

    private static T Make<T>(Action<Dictionary<string, Func<object?[], object?>>> setup)
        where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        setup(((Stub)(object)proxy).Handlers);
        return proxy;
    }

    private static IForgeRegistry Registry(IForgeProvider forge) =>
        Make<IForgeRegistry>(h => h["Resolve"] = _ => forge);

    private static PrSummary Pr(int number, PrState state, string sha, string updated) =>
        new(new PrRef("github", "Acme/Alpha", number), $"PR {number}", "bot", state, false, sha, new BranchName("h"), new BranchName("main"), DateTimeOffset.Parse(updated, System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public async Task A_repo_file_is_read_at_the_clone_head()
    {
        var git = Make<IGitProvider>(h =>
        {
            h["ResolveCommitAsync"] = a => Task.FromResult("abc123");
            h["ReadTextAsync"] = a => Task.FromResult($"text of {a[2]} at {a[1]} in {a[0]}");
        });

        var file = await new GitTwinRepoFileSource(new Directory(Info()), Mapped(), () => git).ReadAsync("alpha", "Directory.Packages.props", Ct);

        Assert.Equal(new TwinRepoFile("abc123", "text of Directory.Packages.props at abc123 in /clones/alpha"), file);
    }

    [Fact]
    public async Task A_missing_file_an_unmapped_project_or_no_git_module_answers_null()
    {
        var missing = Make<IGitProvider>(h =>
        {
            h["ResolveCommitAsync"] = a => Task.FromResult("abc123");
            h["ReadTextAsync"] = a => Task.FromException<string>(new FileNotFoundException("no file"));
        });
        Assert.Null(await new GitTwinRepoFileSource(new Directory(Info()), Mapped(), () => missing).ReadAsync("alpha", "x", Ct));
        Assert.Null(await new GitTwinRepoFileSource(new Directory(Info()), Mapped(), () => missing).ReadAsync("other", "x", Ct));
        Assert.Null(await new GitTwinRepoFileSource(new Directory(Info()), Mapped(), () => null).ReadAsync("alpha", "x", Ct));
        Assert.Null(await new GitTwinRepoFileSource(new Directory(), Mapped(), () => missing).ReadAsync("alpha", "x", Ct));
    }

    [Fact]
    public async Task Each_pull_request_yields_one_event_for_its_current_state()
    {
        var forge = Make<IForgeProvider>(h => h["ListPrsAsync"] = _ => Task.FromResult(new PagedResult<PrSummary>(
            [Pr(1, PrState.Open, "s1", "2026-11-01T00:00:00Z"), Pr(2, PrState.Merged, "s2", "2026-11-02T00:00:00Z"), Pr(3, PrState.Closed, "s3", "2026-11-03T00:00:00Z")], false)));

        var events = await new ForgeTwinPullRequestEventSource(new Directory(Info()), Mapped(), () => Registry(forge)).ListAsync("alpha", Ct);

        Assert.Equal(
            [("opened", false), ("closed", true), ("closed", false)],
            events.Select(e => (e.Action, e.Merged)));
        Assert.Equal("github:Acme/Alpha#2", events[1].PrNodeId);
        Assert.Equal("s2", events[1].HeadSha);
    }

    [Fact]
    public async Task Pull_request_listing_stops_at_the_page_cap()
    {
        var calls = 0;
        var forge = Make<IForgeProvider>(h => h["ListPrsAsync"] = _ =>
        {
            calls++;
            return Task.FromResult(new PagedResult<PrSummary>([Pr(calls, PrState.Open, "s", "2026-11-01T00:00:00Z")], true));
        });

        var events = await new ForgeTwinPullRequestEventSource(new Directory(Info()), Mapped(), () => Registry(forge), maxPages: 3).ListAsync("alpha", Ct);

        Assert.Equal((3, 3), (calls, events.Count));
    }

    [Fact]
    public async Task Ci_runs_are_the_finished_checks_of_the_latest_merged_pull_request()
    {
        var forge = Make<IForgeProvider>(h =>
        {
            h["ListPrsAsync"] = _ => Task.FromResult(new PagedResult<PrSummary>(
                [Pr(1, PrState.Merged, "old", "2026-11-01T00:00:00Z"), Pr(2, PrState.Merged, "new", "2026-11-05T00:00:00Z")], false));
            h["GetChecksAsync"] = a => Task.FromResult<IReadOnlyList<CheckRun>>(
                [new("build", CheckState.Success, (string)a[1]!, null), new("test", CheckState.Failure, (string)a[1]!, null), new("lint", CheckState.Pending, (string)a[1]!, null), new("docs", CheckState.Skipped, (string)a[1]!, null)]);
        });

        var runs = await new ForgeTwinCiRunSource(new Directory(Info()), Mapped(), () => Registry(forge)).ListAsync("alpha", Ct);

        Assert.Equal([("build", true), ("test", false)], runs.Select(r => (r.RunId, r.Passed)));
        Assert.All(runs, r => Assert.Equal(DateTimeOffset.Parse("2026-11-05T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture), r.CompletedAt));
    }

    [Fact]
    public async Task Without_a_forge_a_mapped_repo_or_a_merged_pull_request_the_forge_sources_answer_nothing()
    {
        var empty = Make<IForgeProvider>(h => h["ListPrsAsync"] = _ => Task.FromResult(new PagedResult<PrSummary>([], false)));

        Assert.Empty(await new ForgeTwinPullRequestEventSource(new Directory(Info()), Mapped(), () => null).ListAsync("alpha", Ct));
        Assert.Empty(await new ForgeTwinPullRequestEventSource(new Directory(Info()), Mapped(), () => Registry(empty)).ListAsync("other", Ct));
        Assert.Empty(await new ForgeTwinCiRunSource(new Directory(Info()), Mapped(), () => null).ListAsync("alpha", Ct));
        Assert.Empty(await new ForgeTwinCiRunSource(new Directory(Info()), Mapped(), () => Registry(empty)).ListAsync("alpha", Ct));
    }
}
