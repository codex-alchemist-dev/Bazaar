using Bazaar.Server.Git;
using Bazaar.Server.Tests.Vault.Git;
using Bazaar.Server.Vault.Git;
using Bazaar.Server.Vault.Search;
using Bazaar.Server.Vault.Writes;
using LibGit2Sharp;
using MergeResult = Bazaar.Server.Git.MergeResult;

namespace Bazaar.Server.Tests.Vault.Writes;

/// <summary>A failed Vault write puts the checkout back, so the next commit sweeps nothing of it in (doc 18, write path).</summary>
public sealed class VaultWriterRollbackTests : IDisposable
{
    private const string _otherId = "01J5Q2R0000000000000000000";
    private static readonly Guid _docId = Guid.Parse("0196a7c4-0000-7000-8000-00000000000c");

    private readonly TempGitRepository _repo;
    private readonly FailingCommitGit _git = new(new LibGit2GitProvider());
    private readonly VaultWriter _writer;

    public VaultWriterRollbackTests()
    {
        _repo = new TempGitRepository(
            ("other.md", $"---\nid: {_otherId}\ntype: memory\ntitle: Other Doc\n---\n\nOther body.\n"),
            ("doc.md", "See [[other]] and [[other.md]].\n"),
            ("decisions/0001-old.md", "---\nid: 01J5Q2R0000000000000000001\ntype: decision\ntitle: Old\nstatus: accepted\n---\n\nOld.\n"));
        _writer = new VaultWriter(_git, _repo.Checkout, TempGitRepository.Writer);
    }

    public void Dispose()
    {
        _writer.Dispose();
        _repo.Dispose();
    }

    [Fact]
    public async Task A_failed_commit_restores_the_moved_file_and_the_rewritten_links()
    {
        var before = TempGitRepository.HeadOf(_repo.Checkout);
        _git.FailNextCommits = 1;

        await Assert.ThrowsAsync<GitOperationException>(() => _writer.MoveAsync(
            new VaultMoveRequest(_docId, "other.md", "archive/other.md", "agent-ana", null, null, VaultCaller.Owner),
            CancellationToken.None));

        Assert.True(File.Exists(Path.Combine(_repo.Checkout, "other.md")));
        Assert.False(File.Exists(Path.Combine(_repo.Checkout, "archive", "other.md")));
        Assert.False(Directory.Exists(Path.Combine(_repo.Checkout, "archive")));
        Assert.Equal("See [[other]] and [[other.md]].\n", TempGitRepository.ReadFile(_repo.Checkout, "doc.md"));
        Assert.Equal(before, TempGitRepository.HeadOf(_repo.Checkout));

        // The writer is still usable: the same move now succeeds.
        var retry = await _writer.MoveAsync(
            new VaultMoveRequest(_docId, "other.md", "archive/other.md", "agent-ana", null, null, VaultCaller.Owner),
            CancellationToken.None);
        Assert.Equal(VaultEditOutcome.Merged, retry.Outcome);
    }

    [Fact]
    public async Task A_failed_decision_commit_leaves_no_file_behind_and_the_number_is_reused()
    {
        _git.FailNextCommits = 1;
        var draft = new DecisionDraft(Guid.NewGuid(), "use-postgres", "Use PostgreSQL", "We keep Postgres.", "agent-ana", ["decisions/0001-old.md"]);
        var oldText = TempGitRepository.ReadFile(_repo.Checkout, "decisions/0001-old.md");

        await Assert.ThrowsAsync<GitOperationException>(() => _writer.CreateDecisionAsync(draft, CancellationToken.None));

        Assert.False(File.Exists(Path.Combine(_repo.Checkout, "decisions", "0002-use-postgres.md")));
        Assert.Equal(oldText, TempGitRepository.ReadFile(_repo.Checkout, "decisions/0001-old.md"));
        Assert.Equal(0, TempGitRepository.DirtyEntryCount(_repo.Checkout));

        var retry = await _writer.CreateDecisionAsync(draft, CancellationToken.None);
        Assert.Equal(2, retry.DecisionNumber);
    }

    [Fact]
    public async Task A_failed_write_leaves_no_path_that_the_next_successful_write_would_commit()
    {
        _git.FailNextCommits = 1;
        await Assert.ThrowsAsync<GitOperationException>(() => _writer.CreateDecisionAsync(
            new DecisionDraft(Guid.NewGuid(), "ghost", "Ghost", "Never lands.", "agent-ana"), CancellationToken.None));

        var next = await _writer.CreateDecisionAsync(
            new DecisionDraft(Guid.NewGuid(), "real", "Real", "Lands.", "agent-ana"), CancellationToken.None);

        var head = TempGitRepository.HeadOf(_repo.Checkout);
        using var repo = new Repository(_repo.Checkout);
        var commit = repo.Lookup<Commit>(head);
        var changed = repo.Diff.Compare<TreeChanges>(commit.Parents.Single().Tree, commit.Tree).Select(c => c.Path).ToList();
        Assert.Equal(["decisions/0002-real.md"], changed);
        Assert.Equal(2, next.DecisionNumber);
        Assert.Equal(0, TempGitRepository.DirtyEntryCount(_repo.Checkout));
    }

    [Fact]
    public async Task A_rollback_that_cannot_complete_refuses_further_writes()
    {
        _git.FailNextCommits = 1;
        _git.OnFail = () =>
        {
            // Make the rollback impossible: a directory sits where a superseded record has to be restored.
            var path = Path.Combine(_repo.Checkout, "decisions", "0001-old.md");
            File.Delete(path);
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "x"), "x");
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _writer.CreateDecisionAsync(
            new DecisionDraft(Guid.NewGuid(), "stuck", "Stuck", "Body.", "agent-ana", ["decisions/0001-old.md"]), CancellationToken.None));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _writer.CreateDecisionAsync(
            new DecisionDraft(Guid.NewGuid(), "next", "Next", "Body.", "agent-ana"), CancellationToken.None));
    }

    [Fact]
    public async Task A_provider_that_cannot_unstage_makes_a_failed_write_refuse_later_writes()
    {
        _git.FailNextCommits = 1;
        _git.UnstageSupported = false;

        await Assert.ThrowsAsync<InvalidOperationException>(() => _writer.CreateDecisionAsync(
            new DecisionDraft(Guid.NewGuid(), "ghost", "Ghost", "Never lands.", "agent-ana"), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _writer.CreateDecisionAsync(
            new DecisionDraft(Guid.NewGuid(), "next", "Next", "Body.", "agent-ana"), CancellationToken.None));

        // The files are restored; the writer refuses, so nothing further is committed.
        Assert.False(File.Exists(Path.Combine(_repo.Checkout, "decisions", "0002-ghost.md")));
        Assert.Single(Directory.GetFiles(Path.Combine(_repo.Checkout, "decisions")));
    }

    /// <summary>Stages the whole checkout like the real commit does, then fails, so the index holds the write too.</summary>
    private sealed class FailingCommitGit(IGitProvider inner) : IGitProvider
    {
        public int FailNextCommits { get; set; }

        public Action? OnFail { get; set; }

        public Task<string> CommitAsync(string checkoutPath, string message, GitIdentity author, CancellationToken ct)
        {
            if (FailNextCommits > 0)
            {
                FailNextCommits--;
                using (var repo = new Repository(checkoutPath))
                {
                    Commands.Stage(repo, "*");
                }

                OnFail?.Invoke();
                throw new GitOperationException("Injected commit failure.", null);
            }

            return inner.CommitAsync(checkoutPath, message, author, ct);
        }

        public Task<string> AddWorktreeAsync(string repoPath, string branch, string worktreePath, CancellationToken ct) =>
            inner.AddWorktreeAsync(repoPath, branch, worktreePath, ct);

        public Task<IReadOnlyList<WorktreeInfo>> ListWorktreesAsync(string repoPath, CancellationToken ct) =>
            inner.ListWorktreesAsync(repoPath, ct);

        public Task<IReadOnlyList<string>> PruneWorktreesAsync(string repoPath, CancellationToken ct) =>
            inner.PruneWorktreesAsync(repoPath, ct);

        public Task<MergeResult> MergeAsync(string checkoutPath, string branch, GitIdentity author, CancellationToken ct, string? message = null) =>
            inner.MergeAsync(checkoutPath, branch, author, ct, message);

        public Task<string> HeadAsync(string checkoutPath, CancellationToken ct) => inner.HeadAsync(checkoutPath, ct);

        public bool UnstageSupported { get; set; } = true;

        public Task UnstageAsync(string checkoutPath, IReadOnlyCollection<string> paths, CancellationToken ct) =>
            UnstageSupported ? inner.UnstageAsync(checkoutPath, paths, ct) : throw new NotSupportedException("No unstage.");

        public Task AbortMergeAsync(string checkoutPath, CancellationToken ct) => inner.AbortMergeAsync(checkoutPath, ct);

        public Task<IReadOnlyList<DiffEntry>> DiffAsync(string repoPath, string oldSha, string newSha, CancellationToken ct) =>
            inner.DiffAsync(repoPath, oldSha, newSha, ct);

        public Task<string> ResolveCommitAsync(string repoPath, string commitish, CancellationToken ct) =>
            inner.ResolveCommitAsync(repoPath, commitish, ct);

        public Task<IReadOnlyList<string>> ListFilesAsync(string repoPath, string commitSha, CancellationToken ct) =>
            inner.ListFilesAsync(repoPath, commitSha, ct);

        public Task<string> ReadTextAsync(string repoPath, string commitSha, string path, CancellationToken ct) =>
            inner.ReadTextAsync(repoPath, commitSha, path, ct);

        public Task<IReadOnlyList<GitCommitInfo>> ListCommitsAsync(string repoPath, string? excludeSha, string includeSha, CancellationToken ct) =>
            inner.ListCommitsAsync(repoPath, excludeSha, includeSha, ct);

        public Task<RecoveryReport> RecoverAsync(string repoPath, CancellationToken ct) => inner.RecoverAsync(repoPath, ct);
    }
}
