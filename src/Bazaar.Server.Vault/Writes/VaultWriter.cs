using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Bazaar.Server.Git;
using Bazaar.Server.Vault.Git;

namespace Bazaar.Server.Vault.Writes;

/// <summary>
/// The single write path into one Vault repository (doc 18, "Write path", C24). Agents submit a branch they edited in
/// their own worktree; the writer merges it into the main checkout and records the commit with Bazaar trailers.
/// Decision records are created here too, so numbering stays in one place.
/// </summary>
/// <remarks>
/// <para>
/// <b>Queues.</b> Submissions for one document id run one at a time. Every commit to the Vault also takes the vault
/// lane, so only one commit lands at a time per repository. Both queues are in-process; a multi-process host adds its
/// own lock above this class.
/// </para>
/// <para>
/// <b>Conflicts.</b> Overlapping edits abort the merge, keep the agent's branch, and return the conflicting paths so
/// the caller can post a conflict card. Nothing is committed and the main checkout is left clean.
/// </para>
/// <para>
/// <b>Frozen decisions:</b> a branch that changes a non-proposed decision record is refused (see
/// <see cref="DecisionImmutability"/>). Moves and renames live in <c>VaultWriter.Move.cs</c>.
/// <b>Not yet here:</b> memory batching, the conflict card itself, and the indexer hook (owned by other threads).
/// </para>
/// </remarks>
public sealed partial class VaultWriter : IVaultWriter, IDisposable
{
    private const string _decisionsFolder = "decisions";

    private readonly IGitProvider _git;
    private readonly string _repoPath;
    private readonly GitIdentity _writer;
    private readonly SemaphoreSlim _vaultLane = new(1, 1);
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _documentQueues = new();
    private readonly IVaultCommitObserver? _observer;
    private volatile bool _refusingWrites;

    /// <param name="observer">
    /// Told about every commit the writer lands (the indexer hook). Null for no hook. Runs inside the vault lane, so the
    /// observer must not call back into this writer.
    /// </param>
    public VaultWriter(IGitProvider git, string repoPath, GitIdentity writer, IVaultCommitObserver? observer = null)
    {
        _git = git ?? throw new ArgumentNullException(nameof(git));
        _repoPath = repoPath ?? throw new ArgumentNullException(nameof(repoPath));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _observer = observer;
    }

    /// <summary>
    /// Merges an agent's edit branch into the main checkout and records the commit. The result carries the head before and
    /// after, so the indexer can process <c>(OldCommit, NewCommit)</c>.
    /// </summary>
    public async Task<VaultEditResult> SubmitAsync(VaultEditRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Branch);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.AgentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.BaseCommit);
        ValidateTrailerValue(request.AgentId, nameof(request.AgentId));
        ValidateTrailerValue(request.BaseCommit, nameof(request.BaseCommit));
        ValidateOptionalTrailerValue(request.GcId, nameof(request.GcId));
        ValidateOptionalTrailerValue(request.TaskId, nameof(request.TaskId));
        foreach (var (key, value) in request.ExtraTrailers ?? [])
        {
            ValidateTrailerValue(key, nameof(request.ExtraTrailers));
            ValidateTrailerValue(value, nameof(request.ExtraTrailers));
        }

        using var documentLease = await AcquireAsync(_documentQueues.GetOrAdd(request.DocId, _ => new SemaphoreSlim(1, 1)), ct);
        using var laneLease = await AcquireAsync(_vaultLane, ct);

        ThrowIfRefusingWrites();
        var oldCommit = await _git.HeadAsync(_repoPath, ct);

        // Frozen decisions are checked on the branch's own changes, before anything touches the main checkout.
        var frozen = await DecisionImmutability.FindViolationsAsync(_git, _repoPath, request.BaseCommit, request.Branch, ct);
        if (frozen.Count > 0)
        {
            return new VaultEditResult(VaultEditOutcome.Refused, oldCommit, oldCommit, frozen, null);
        }

        var message = BuildMergeMessage(request);

        MergeResult merge;
        try
        {
            merge = await _git.MergeAsync(_repoPath, request.Branch, _writer, ct, message);
        }
        catch
        {
            // Never leave a half-merged checkout behind for the next writer.
            await _git.AbortMergeAsync(_repoPath, CancellationToken.None);
            throw;
        }

        if (merge.Outcome == GitMergeOutcome.Conflicted)
        {
            await _git.AbortMergeAsync(_repoPath, ct);
            return new VaultEditResult(VaultEditOutcome.Conflicted, oldCommit, oldCommit, merge.ConflictPaths, null);
        }

        var outcome = merge.Outcome == GitMergeOutcome.UpToDate ? VaultEditOutcome.UpToDate : VaultEditOutcome.Merged;
        var newCommit = merge.CommitSha ?? oldCommit;
        if (outcome == VaultEditOutcome.Merged)
        {
            await NotifyAsync(oldCommit, newCommit, ct);
        }

        return new VaultEditResult(outcome, oldCommit, newCommit, [], null);
    }

    /// <summary>
    /// Creates a decision record at <c>decisions/NNNN-&lt;slug&gt;.md</c> with the next free number and commits it. The
    /// number is assigned under the vault lane, so two concurrent decisions never share one.
    /// </summary>
    /// <remarks>
    /// Idempotent by <see cref="DecisionDraft.DocId"/>: a second draft with the same id returns the number of the record
    /// already written and commits nothing, so a caller that retries after a crash never creates a second file.
    /// </remarks>
    public async Task<VaultEditResult> CreateDecisionAsync(DecisionDraft draft, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.AgentId);
        ValidateTrailerValue(draft.AgentId, nameof(draft.AgentId));
        ValidateSlug(draft.Slug);
        ValidateFrontMatterTitle(draft.Title);
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.Body);
        foreach (var reference in draft.Supersedes ?? [])
        {
            ValidateFrontMatterReference(reference, nameof(draft.Supersedes));
        }

        if (draft.DecidedIn is not null)
        {
            ValidateFrontMatterReference(draft.DecidedIn, nameof(draft.DecidedIn));
        }

        using var documentLease = await AcquireAsync(_documentQueues.GetOrAdd(draft.DocId, _ => new SemaphoreSlim(1, 1)), ct);
        using var laneLease = await AcquireAsync(_vaultLane, ct);

        ThrowIfRefusingWrites();
        var oldCommit = await _git.HeadAsync(_repoPath, ct);
        var decisionsDirectory = Path.Combine(_repoPath, _decisionsFolder);
        if (FindDecisionNumber(decisionsDirectory, ToUlid(draft.DocId)) is { } existing)
        {
            return new VaultEditResult(VaultEditOutcome.UpToDate, oldCommit, oldCommit, [], existing);
        }

        var number = NextDecisionNumber(decisionsDirectory);
        var relativePath = $"{_decisionsFolder}/{number:D4}-{draft.Slug}.md";
        var fullPath = Path.Combine(_repoPath, relativePath);

        var message = new StringBuilder($"Decision {number:D4}: {draft.Title}");
        message.Append("\n\n");
        AppendTrailers(message, draft.AgentId, gcId: null, taskId: null, baseCommit: oldCommit);
        var newCommit = await CommitWithRollbackAsync(
            oldCommit,
            async journal =>
            {
                journal.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                await journal.WriteTextAsync(fullPath, RenderDecision(draft), ct);
                await MarkSupersededAsync(journal, decisionsDirectory, draft.Supersedes, ct);
            },
            message.ToString(),
            ct);
        await NotifyAsync(oldCommit, newCommit, ct);

        return new VaultEditResult(VaultEditOutcome.Merged, oldCommit, newCommit, [], number);
    }

    /// <summary>
    /// Flips each accepted decision the new record replaces to <c>superseded</c>, in the same commit as the new record. This is
    /// the one edit <see cref="DecisionImmutability"/> allows on a frozen decision. Proposed and already superseded records
    /// and references with no file are left alone.
    /// </summary>
    private static async Task MarkSupersededAsync(VaultWriteJournal journal, string decisionsDirectory, IReadOnlyList<string>? references, CancellationToken ct)
    {
        foreach (var reference in references ?? [])
        {
            var name = reference.StartsWith("decisions/", StringComparison.Ordinal) ? reference["decisions/".Length..] : reference;
            if (name.EndsWith(".md", StringComparison.Ordinal))
            {
                name = name[..^3];
            }

            if (name.Contains('/', StringComparison.Ordinal) || name.Contains("..", StringComparison.Ordinal))
            {
                continue;
            }

            var target = Path.Combine(decisionsDirectory, name + ".md");
            if (!File.Exists(target))
            {
                continue;
            }

            var text = await File.ReadAllTextAsync(target, ct);
            var flipped = AcceptedStatusLine().Replace(text, "status: superseded${eol}", 1);
            if (!string.Equals(text, flipped, StringComparison.Ordinal))
            {
                await journal.WriteTextAsync(target, flipped, ct);
            }
        }
    }

    [GeneratedRegex("^status: accepted(?<eol>\\r?)$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex AcceptedStatusLine();

    /// <summary>
    /// Runs <paramref name="change"/> (the file edits of one write) and commits it. When the change or the commit fails,
    /// every touched path is put back, so the next commit (which stages the whole checkout) has nothing of this write to
    /// sweep in. Fail closed: if the rollback cannot complete, the writer refuses every later write until the host is
    /// restarted and the checkout recovered. A commit that did land (HEAD moved) is never rolled back.
    /// </summary>
    private async Task<string> CommitWithRollbackAsync(string oldCommit, Func<VaultWriteJournal, Task> change, string message, CancellationToken ct)
    {
        var journal = new VaultWriteJournal();
        try
        {
            await change(journal);
            return await _git.CommitAsync(_repoPath, message, _writer, ct);
        }
        catch (Exception failure)
        {
            try
            {
                if (string.Equals(await _git.HeadAsync(_repoPath, CancellationToken.None), oldCommit, StringComparison.Ordinal))
                {
                    journal.Rollback();
                    await _git.UnstageAsync(_repoPath, journal.RelativePaths(_repoPath), CancellationToken.None);
                }
            }
            catch (Exception rollbackFailure)
            {
                _refusingWrites = true;
                throw new InvalidOperationException(
                    "A Vault write failed and its changes could not be rolled back; further writes are refused.",
                    new AggregateException(failure, rollbackFailure));
            }

            throw;
        }
    }

    private void ThrowIfRefusingWrites()
    {
        if (_refusingWrites)
        {
            throw new InvalidOperationException("The Vault writer refuses writes: an earlier failed write could not be rolled back.");
        }
    }

    private async Task NotifyAsync(string oldCommit, string newCommit, CancellationToken ct)
    {
        if (_observer is not null)
        {
            await _observer.OnCommitAsync(oldCommit, newCommit, ct);
        }
    }

    /// <summary>Releases the vault lane. In-flight submissions should finish before the writer is disposed.</summary>
    public void Dispose() => _vaultLane.Dispose();

    private static string BuildMergeMessage(VaultEditRequest request)
    {
        var message = new StringBuilder($"Merge {request.Branch} into vault");
        message.Append("\n\n");
        AppendTrailers(message, request.AgentId, request.GcId, request.TaskId, request.BaseCommit);
        if (request.ExtraTrailers is not null)
        {
            foreach (var (key, value) in request.ExtraTrailers)
            {
                message.Append(key).Append(": ").Append(value).Append('\n');
            }
        }

        return message.ToString();
    }

    private static void AppendTrailers(StringBuilder message, string agentId, string? gcId, string? taskId, string baseCommit)
    {
        message.Append("Bazaar-Agent: ").Append(agentId).Append('\n');
        if (gcId is not null)
        {
            message.Append("Bazaar-GC: ").Append(gcId).Append('\n');
        }

        if (taskId is not null)
        {
            message.Append("Bazaar-Task: ").Append(taskId).Append('\n');
        }

        message.Append("Bazaar-Edit-Base: ").Append(baseCommit).Append('\n');
    }

    /// <summary>Next free decision number: one more than the highest <c>NNNN-</c> prefix in the folder, starting at 1.</summary>
    internal static int NextDecisionNumber(string decisionsDirectory)
    {
        if (!Directory.Exists(decisionsDirectory))
        {
            return 1;
        }

        var highest = Directory.EnumerateFiles(decisionsDirectory, "*.md")
            .Select(path => DecisionPrefix().Match(Path.GetFileName(path)))
            .Where(match => match.Success)
            .Select(match => int.Parse(match.Groups["number"].Value, System.Globalization.CultureInfo.InvariantCulture))
            .DefaultIfEmpty(0)
            .Max();
        return highest + 1;
    }

    /// <summary>
    /// Number of the decision record whose front matter carries <paramref name="ulid"/> (<c>id:</c> is the second line,
    /// see <see cref="RenderDecision"/>), or null when no record has it.
    /// </summary>
    internal static int? FindDecisionNumber(string decisionsDirectory, string ulid)
    {
        if (!Directory.Exists(decisionsDirectory))
        {
            return null;
        }

        var idLine = "id: " + ulid;
        foreach (var path in Directory.EnumerateFiles(decisionsDirectory, "*.md"))
        {
            var match = DecisionPrefix().Match(Path.GetFileName(path));
            if (!match.Success)
            {
                continue;
            }

            var head = File.ReadLines(path).Take(2).ToArray();
            if (head.Length == 2 && head[1] == idLine)
            {
                return int.Parse(match.Groups["number"].Value, System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        return null;
    }

    /// <summary>
    /// The 26-character Crockford base32 form of a document id (doc 18: front-matter ids are ULIDs). The 128 bits are
    /// read big-endian from the id's text form, so a time-ordered UUID v7 keeps its time order.
    /// </summary>
    internal static string ToUlid(Guid id) => VaultUlid.ToUlid(id);

    private static string RenderDecision(DecisionDraft draft)
    {
        var builder = new StringBuilder();
        builder.Append("---\n");
        builder.Append("id: ").Append(ToUlid(draft.DocId)).Append('\n');
        builder.Append("type: decision\n");
        builder.Append("title: ").Append(draft.Title).Append('\n');
        builder.Append("status: proposed\n");
        if (draft.Supersedes is { Count: > 0 })
        {
            builder.Append("supersedes:\n");
            foreach (var reference in draft.Supersedes)
            {
                builder.Append("  - ").Append(reference).Append('\n');
            }
        }

        if (draft.DecidedIn is not null)
        {
            builder.Append("decidedIn: ").Append(draft.DecidedIn).Append('\n');
        }

        builder.Append("---\n\n");
        builder.Append(draft.Body.TrimEnd()).Append('\n');
        return builder.ToString();
    }

    /// <summary>References are written unquoted into YAML, so only path-like characters are allowed.</summary>
    private static void ValidateFrontMatterReference(string reference, string paramName)
    {
        if (string.IsNullOrWhiteSpace(reference) || !ReferencePattern().IsMatch(reference))
        {
            throw new ArgumentException("A reference may hold only letters, digits and - _ . / characters.", paramName);
        }
    }

    private static void ValidateSlug(string slug)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        if (!SlugPattern().IsMatch(slug))
        {
            throw new ArgumentException("Slug must be lowercase letters, digits and single hyphens.", nameof(slug));
        }
    }

    /// <summary>Doc 18 forbids these characters in front-matter titles: # | ^ : %% [[ ]].</summary>
    private static void ValidateFrontMatterTitle(string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if (title.IndexOfAny(['#', '|', '^', ':']) >= 0 || title.Contains("%%", StringComparison.Ordinal)
            || title.Contains("[[", StringComparison.Ordinal) || title.Contains("]]", StringComparison.Ordinal))
        {
            throw new ArgumentException("Title contains a character that front matter forbids (# | ^ : %% [[ ]]).", nameof(title));
        }
    }

    private static void ValidateTrailerValue(string value, string paramName)
    {
        if (value.Contains('\n') || value.Contains('\r'))
        {
            throw new ArgumentException("Trailer values must be single-line.", paramName);
        }
    }

    private static void ValidateOptionalTrailerValue(string? value, string paramName)
    {
        if (value is not null)
        {
            ValidateTrailerValue(value, paramName);
        }
    }

    private static async Task<IDisposable> AcquireAsync(SemaphoreSlim gate, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        return new Lease(gate);
    }

    [GeneratedRegex("^(?<number>[0-9]{4})-", RegexOptions.CultureInvariant)]
    private static partial Regex DecisionPrefix();

    [GeneratedRegex("^[A-Za-z0-9._/-]+\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReferencePattern();

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*\\z", RegexOptions.CultureInvariant)]
    private static partial Regex SlugPattern();

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                gate.Release();
            }
        }
    }
}
