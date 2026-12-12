using Bazaar.Contracts.Coding;
using Bazaar.Contracts.Wire;
using Bazaar.Degradation;
using Bazaar.Server.CodingStore;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Git;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CodingReview.Sources.Tests;

public sealed class ReviewContextSourcesTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private static readonly ReviewPullRequestRef _pr = new("acme/sample", 7, "aaaaaaa", "bbbbbbb");

    [Fact]
    public void A_patch_splits_into_hunks_with_their_start_lines()
    {
        const string patch = "diff --git a/f b/f\n--- a/f\n+++ b/f\n@@ -1,2 +1,2 @@\n a\n-b\n+c\n@@ -10 +10,2 @@\n x\n+y\n";
        var hunks = PatchHunks.Split(patch);
        Assert.Equal(2, hunks.Count);
        Assert.Equal((1, 1), (hunks[0].OldStart, hunks[0].NewStart));
        Assert.Equal((10, 10), (hunks[1].OldStart, hunks[1].NewStart));
        Assert.Contains("-b", hunks[0].Body.Text);
        Assert.DoesNotContain("diff --git", hunks[0].Body.Text);
        Assert.Equal(UntrustedTextSource.Diff, hunks[0].Body.Source);
        Assert.Empty(PatchHunks.Split(""));
    }

    [Fact]
    public async Task The_diff_comes_from_the_registered_clone_and_is_capped()
    {
        var git = new FakeGit([new WorkingTreeChange("a.txt", null, DiffChangeKind.Added, "@@ -0,0 +1 @@\n+hi\n"), new WorkingTreeChange("b.txt", null, DiffChangeKind.Modified, "@@ -1 +1 @@\n-x\n+y\n")]);
        var sources = Make(new ServiceCollection().AddSingleton<IGitProvider>(git).AddSingleton<IGitRepositoryDirectory>(new Dir()), new ReviewSourcesOptions(MaxFiles: 1));
        var files = await sources.GetDiffAsync(_pr, _ct);
        var file = Assert.Single(files);
        Assert.Equal("a.txt", file.Path.Text);
        Assert.Equal(ReviewChangeKind.Added, file.Kind);
        Assert.Single(file.Hunks);
        Assert.Equal(("/clones/sample", "aaaaaaa", "bbbbbbb"), git.Seen);
    }

    [Fact]
    public async Task An_unknown_repository_is_unavailable_not_empty()
    {
        var sources = Make(new ServiceCollection().AddSingleton<IGitProvider>(new FakeGit([])).AddSingleton<IGitRepositoryDirectory>(new Dir()));
        await Assert.ThrowsAsync<PartUnavailableException>(() => sources.GetDiffAsync(_pr with { Repository = "other/repo" }, _ct));
    }

    [Fact]
    public async Task Without_the_ports_a_read_is_unavailable_and_the_card_reads_are_null()
    {
        var sources = Make(new ServiceCollection());
        await Assert.ThrowsAsync<PartUnavailableException>(() => sources.GetDiffAsync(_pr, _ct));
        await Assert.ThrowsAsync<PartUnavailableException>(() => sources.GetCheckSummaryAsync(_pr, _ct));
        Assert.Null(await sources.GetTaskCardAsync(_pr, _ct));
        Assert.Null(await sources.GetGcThreadAsync(_pr, _ct));
    }

    [Fact]
    public async Task The_card_and_its_chat_come_from_the_lookup_and_the_context_reader()
    {
        var gc = Guid.NewGuid();
        var msg = Guid.NewGuid();
        var sources = Make(new ServiceCollection()
            .AddSingleton<IReviewCardLookup>(new Lookup(new ReviewCard(Guid.NewGuid(), "Fix add", gc, msg)))
            .AddSingleton<IGcAgentContextReader>(new Tail([Message(gc, msg, "Please fix add", "Dom"), Message(gc, Guid.NewGuid(), "Done", null)])));
        var card = await sources.GetTaskCardAsync(_pr, _ct);
        Assert.Equal("Fix add", card!.Title.Text);
        Assert.Equal("Please fix add", card.Summary.Text);
        Assert.Equal(UntrustedTextSource.TaskCard, card.Title.Source);
        var thread = await sources.GetGcThreadAsync(_pr, _ct);
        Assert.Equal(["Dom", Guid.Empty.ToString("D")], thread!.Lines.Select(l => l.Author).ToArray());
        Assert.All(thread.Lines, l => Assert.Equal(UntrustedTextSource.GcThread, l.Text.Source));
    }

    [Fact]
    public async Task The_check_summary_uses_the_servers_verdict_and_flags()
    {
        var store = new Checks([Run("fail", ["skip-added"]), Run("pass", [])]);
        var sources = Make(new ServiceCollection().AddSingleton<ICheckRunStore>(store));
        var summary = await sources.GetCheckSummaryAsync(_pr, _ct);
        Assert.False(summary!.Passed);
        Assert.Equal("skip-added", Assert.Single(summary.Flags).Code);
        Assert.Equal("bbbbbbb", store.Asked);

        Assert.Null(await Make(new ServiceCollection().AddSingleton<ICheckRunStore>(new Checks([]))).GetCheckSummaryAsync(_pr, _ct));
        var old = await Make(new ServiceCollection().AddSingleton<ICheckRunStore>(new Checks([Run(null, [])]))).GetCheckSummaryAsync(_pr, _ct);
        Assert.True(old!.Passed);
    }

    [Fact]
    public async Task A_real_repository_diff_between_two_commits_has_hunks()
    {
        var dir = Path.Combine(Path.GetTempPath(), "review-sources-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using (var repo = new LibGit2Sharp.Repository(LibGit2Sharp.Repository.Init(dir)))
            {
                var sig = new LibGit2Sharp.Signature("t", "t@bazaar.invalid", DateTimeOffset.UtcNow);
                File.WriteAllText(Path.Combine(dir, "add.sh"), "echo $(($1 - $2))\n");
                LibGit2Sharp.Commands.Stage(repo, "*");
                var first = repo.Commit("base", sig, sig, new LibGit2Sharp.CommitOptions());
                File.WriteAllText(Path.Combine(dir, "add.sh"), "echo $(($1 + $2))\n");
                File.WriteAllText(Path.Combine(dir, "new.txt"), "n\n");
                LibGit2Sharp.Commands.Stage(repo, "*");
                var second = repo.Commit("fix", sig, sig, new LibGit2Sharp.CommitOptions());
                var git = new Bazaar.Server.Vault.Git.LibGit2GitProvider();
                var sources = Make(new ServiceCollection().AddSingleton<IGitProvider>(git).AddSingleton<IGitRepositoryDirectory>(new Dir(dir)));
                var files = await sources.GetDiffAsync(new ReviewPullRequestRef("acme/sample", 1, first.Sha, second.Sha), _ct);
                Assert.Equal(["add.sh", "new.txt"], files.Select(f => f.Path.Text).ToArray());
                Assert.Equal(ReviewChangeKind.Modified, files[0].Kind);
                Assert.Equal(ReviewChangeKind.Added, files[1].Kind);
                Assert.Contains("+echo $(($1 + $2))", files[0].Hunks[0].Body.Text);
                await Assert.ThrowsAsync<GitOperationException>(() => git.DiffCommitsAsync(dir, first.Sha, "0000000000000000000000000000000000000000", _ct));
            }
        }
        finally
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                f.Attributes = FileAttributes.Normal;
            }

            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void The_module_replaces_the_unavailable_stand_in_whichever_registers_first()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IReviewContextSources>(new Standin());
        new CodingReviewSourcesComponent().AddServices(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        Assert.Equal("ReviewContextSources", provider.GetRequiredService<IReviewContextSources>().GetType().Name);
    }

    [Fact]
    public void The_card_query_is_read_only_and_binds_both_arguments()
    {
        Assert.StartsWith("SELECT", Bazaar.Server.CodingReview.Sources.Postgres.PgReviewCardLookup.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("UPDATE", Bazaar.Server.CodingReview.Sources.Postgres.PgReviewCardLookup.Sql, StringComparison.Ordinal);
        Assert.Contains("$1", Bazaar.Server.CodingReview.Sources.Postgres.PgReviewCardLookup.Sql, StringComparison.Ordinal);
        Assert.Contains("$2", Bazaar.Server.CodingReview.Sources.Postgres.PgReviewCardLookup.Sql, StringComparison.Ordinal);
    }

    private static ReviewContextSources Make(IServiceCollection services, ReviewSourcesOptions? options = null) =>
        new ReviewContextSources(services.BuildServiceProvider(), options ?? new ReviewSourcesOptions());

    private static CheckRunRecord Run(string? verdict, string[] flags) =>
        new(Guid.NewGuid(), "bbbbbbb", null, 0, 1, 0, 0, null, flags, DateTimeOffset.UtcNow, verdict);

    private static WireGcMessage Message(Guid gc, Guid id, string text, string? name) =>
        new(gc, 1, 1, id, Guid.Empty, text, DateTimeOffset.UtcNow, false, [], null, AuthorName: name);

    private sealed class Dir(string path = "/clones/sample") : IGitRepositoryDirectory
    {
        public Task<GitRepositoryInfo?> FindAsync(string repositoryId, CancellationToken cancellationToken) => Task.FromResult<GitRepositoryInfo?>(null);

        public Task<IReadOnlyList<GitRepositoryInfo>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<GitRepositoryInfo>>([new GitRepositoryInfo("sample", new RepoRef("github", "acme/sample"), path, "1", "2")]);
    }

    private sealed class Lookup(ReviewCard? card) : IReviewCardLookup
    {
        public Task<ReviewCard?> FindAsync(string headCommit, int pullRequestNumber, CancellationToken cancellationToken) => Task.FromResult(card);
    }

    private sealed class Tail(IReadOnlyList<WireGcMessage> messages) : IGcAgentContextReader
    {
        public ValueTask<IReadOnlyList<WireGcMessage>> ReadAsync(Guid gcId, long after, long editAfter, long afterEv, int limit, CancellationToken ct) => ValueTask.FromResult(messages);

        public ValueTask<IReadOnlyList<WireGcMessage>> ReadTailAsync(Guid gcId, int limit, CancellationToken ct) => ValueTask.FromResult(messages);
    }

    private sealed class Checks(IReadOnlyList<CheckRunRecord> runs) : ICheckRunStore
    {
        public string? Asked { get; private set; }

        public ValueTask AppendAsync(CheckRunRecord record, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public ValueTask<CheckRunRecord?> GetAsync(Guid id, CancellationToken cancellationToken) => ValueTask.FromResult<CheckRunRecord?>(null);

        public ValueTask<IReadOnlyList<CheckRunRecord>> ListByCommitAsync(string commit, CancellationToken cancellationToken)
        {
            Asked = commit;
            return ValueTask.FromResult(runs);
        }
    }

    private sealed class Standin : IReviewContextSources
    {
        public Task<IReadOnlyList<DiffFile>> GetDiffAsync(ReviewPullRequestRef pullRequest, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TaskCardSummary?> GetTaskCardAsync(ReviewPullRequestRef pullRequest, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GcThreadExcerpt?> GetGcThreadAsync(ReviewPullRequestRef pullRequest, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ReviewCheckSummary?> GetCheckSummaryAsync(ReviewPullRequestRef pullRequest, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeGit(IReadOnlyList<WorkingTreeChange> changes) : IGitProvider
    {
        public (string, string, string)? Seen { get; private set; }

        public Task<IReadOnlyList<WorkingTreeChange>> DiffCommitsAsync(string repoPath, string oldSha, string newSha, CancellationToken ct)
        {
            Seen = (repoPath, oldSha, newSha);
            return Task.FromResult(changes);
        }

        public Task<string> AddWorktreeAsync(string repoPath, string branch, string worktreePath, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<WorktreeInfo>> ListWorktreesAsync(string repoPath, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<string>> PruneWorktreesAsync(string repoPath, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> CommitAsync(string checkoutPath, string message, GitIdentity author, CancellationToken ct) => throw new NotSupportedException();

        public Task<MergeResult> MergeAsync(string checkoutPath, string branch, GitIdentity author, CancellationToken ct, string? message = null) => throw new NotSupportedException();

        public Task<string> HeadAsync(string checkoutPath, CancellationToken ct) => throw new NotSupportedException();

        public Task AbortMergeAsync(string checkoutPath, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<DiffEntry>> DiffAsync(string repoPath, string oldSha, string newSha, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> ResolveCommitAsync(string repoPath, string commitish, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<string>> ListFilesAsync(string repoPath, string commitSha, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> ReadTextAsync(string repoPath, string commitSha, string path, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<GitCommitInfo>> ListCommitsAsync(string repoPath, string? excludeSha, string includeSha, CancellationToken ct) => throw new NotSupportedException();

        public Task<RecoveryReport> RecoverAsync(string repoPath, CancellationToken ct) => throw new NotSupportedException();
    }
}
