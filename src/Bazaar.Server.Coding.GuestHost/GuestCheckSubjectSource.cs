using System.Text;
using System.Text.RegularExpressions;
using Bazaar.Server.Coding.Checks;
using Bazaar.Server.CodingRunner;
using Bazaar.Server.CodingRunner.Handlers;
using Bazaar.Server.Git;

namespace Bazaar.Server.Coding.GuestHost;

/// <summary>
/// <see cref="ICheckSubjectSource"/> for <c>run_checks</c> (doc 17, "Shell and run_checks handlers"). The commit, the base and the changed
/// files are read on the host, from the worktree on the agent's work share, never through the guest and never from the model: a linked
/// worktree's <c>.git</c> file names a host path, so git cannot run in the guest, and the guest is the party being checked. The commands
/// come from <see cref="GuestCheckOptions"/>.
/// </summary>
/// <remarks>
/// The commit is HEAD. The base is the tip of the repository's default branch, the same base <c>CodingGitService.DiffAgainstBaseAsync</c> uses.
/// The changed files are the working tree against that base (committed, staged, unstaged and untracked), because the guest builds the files
/// on the share, not the commit. New text is read through the confined <see cref="IWorktreeFilesSource"/>, old text from git at the base.
/// A rename reads as a modification of the new path with the old path's text. Fail closed: a null subject (the call answers
/// <c>checks_unavailable</c>) when no command is configured, when git or the file store cannot answer, or when a file count or size is over
/// the limits. The base test count has no source yet and stays unknown (null), so the count gate is skipped, as the doc says it is when the
/// base count is not known.
/// </remarks>
public sealed partial class GuestCheckSubjectSource(
    ICodingWorktreeDirectory worktrees,
    IGitProvider git,
    IWorktreeFilesSource files,
    GuestCheckOptions options) : ICheckSubjectSource
{
    private readonly ICodingWorktreeDirectory _worktrees = worktrees ?? throw new ArgumentNullException(nameof(worktrees));
    private readonly IGitProvider _git = git ?? throw new ArgumentNullException(nameof(git));
    private readonly IWorktreeFilesSource _files = files ?? throw new ArgumentNullException(nameof(files));
    private readonly GuestCheckOptions _options = options ?? throw new ArgumentNullException(nameof(options));

    /// <inheritdoc />
    public async ValueTask<CheckSubject?> ResolveAsync(string agentId, string worktreeKey, CancellationToken cancellationToken)
    {
        if (_options.Commands.Count == 0 || string.IsNullOrWhiteSpace(worktreeKey))
        {
            return null;
        }

        var worktree = _worktrees.Find(worktreeKey);
        if (worktree is not { IsActive: true } || !string.Equals(worktree.AgentId, agentId, StringComparison.OrdinalIgnoreCase)
            || !SafeRef().IsMatch(worktree.Repo.DefaultBranch))
        {
            return null;
        }

        var store = _files.FilesFor(worktree);
        if (store is null)
        {
            return null;
        }

        try
        {
            var head = (await _git.HeadAsync(worktree.Path, cancellationToken).ConfigureAwait(false)).Trim();
            var baseCommit = (await _git.ResolveCommitAsync(worktree.Path, worktree.Repo.DefaultBranch, cancellationToken).ConfigureAwait(false)).Trim();
            if (!Sha().IsMatch(head) || !Sha().IsMatch(baseCommit))
            {
                return null;
            }

            var changes = await _git.DiffWorkingTreeAsync(worktree.Path, baseCommit, cancellationToken).ConfigureAwait(false);
            if (changes.Count > _options.MaxChangedFiles)
            {
                return null;
            }

            var changed = new List<ChangedFile>(changes.Count);
            foreach (var change in changes)
            {
                var file = await ReadChangeAsync(worktree.Path, baseCommit, store, change, cancellationToken).ConfigureAwait(false);
                if (file is null)
                {
                    return null;
                }

                changed.Add(file);
            }

            return new CheckSubject(head, baseCommit, BaseTestCount: null, TestCountTolerance: 0, _options.Commands, changed);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (GitOperationException)
        {
            return null;
        }
    }

    private async Task<ChangedFile?> ReadChangeAsync(string worktreePath, string baseCommit, Bazaar.Server.CodingEdit.IWorktreeFiles store, WorkingTreeChange change, CancellationToken ct)
    {
        var kind = change.Kind switch
        {
            DiffChangeKind.Added => ChangeKind.Added,
            DiffChangeKind.Deleted => ChangeKind.Deleted,
            _ => ChangeKind.Modified,
        };

        string? oldText = null;
        if (kind != ChangeKind.Added)
        {
            oldText = Cap(await _git.ReadTextAsync(worktreePath, baseCommit, change.OldPath ?? change.Path, ct).ConfigureAwait(false));
            if (oldText is null)
            {
                return null;
            }
        }

        string? newText = null;
        if (kind != ChangeKind.Deleted)
        {
            var file = await store.ReadAsync(change.Path, ct).ConfigureAwait(false);
            if (file is null || file.Content.Length > _options.MaxFileBytes)
            {
                return null;
            }

            newText = Encoding.UTF8.GetString(file.Content);
        }

        return new ChangedFile(change.Path, kind, oldText, newText);
    }

    private string? Cap(string text) => Encoding.UTF8.GetByteCount(text) <= _options.MaxFileBytes ? text : null;

    [GeneratedRegex("^[0-9a-f]{40}([0-9a-f]{24})?$")]
    private static partial Regex Sha();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9._/-]*$")]
    private static partial Regex SafeRef();
}
