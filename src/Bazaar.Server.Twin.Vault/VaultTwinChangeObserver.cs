using Bazaar.Server.Git;
using Bazaar.Server.Twin;
using Bazaar.Server.Vault.Writes;

namespace Bazaar.Server.Twin.Vault;

/// <summary>Lists the files that differ between two Vault commits (the git provider's diff, bound to the Vault repository).</summary>
public delegate Task<IReadOnlyList<DiffEntry>> VaultDiff(string oldCommit, string newCommit, CancellationToken ct);

/// <summary>
/// Tells the Twin which projects a landed Vault commit touched (doc 25 Digital Twin: "PR merged, tag created, CI done, Kanban edit,
/// Vault change"). A commit that changes <c>projects/&lt;slug&gt;/**</c> signals the project <c>&lt;slug&gt;</c> with
/// <see cref="TwinChangeKind.VaultChanged"/>. The Twin's own generated pages (<c>twin/&lt;slug&gt;/**</c>) never signal, so a rebuild
/// cannot trigger itself. A failed diff or signal is swallowed: the Vault commit is already in git and the weekly full rebuild
/// catches up, so the write path must never fail because the Twin did.
/// </summary>
public sealed class VaultTwinChangeObserver(VaultDiff? diff, Func<ITwinChangeSignal?> signal) : IVaultCommitObserver
{
    private const string _projectsFolder = "projects";

    /// <inheritdoc />
    public async Task OnCommitAsync(string oldCommit, string newCommit, CancellationToken ct)
    {
        if (signal() is not { } twin || diff is null)
        {
            return;
        }

        IReadOnlyList<DiffEntry> changes;
        try
        {
            changes = await diff(oldCommit, newCommit, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return;
        }

        var slugs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            AddSlug(slugs, change.Path);
            AddSlug(slugs, change.OldPath);
        }

        foreach (var slug in slugs)
        {
            try
            {
                await twin.NotifyAsync(slug, TwinChangeKind.VaultChanged, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The next commit or the weekly full rebuild catches up; the signal never fails the Vault write.
            }
        }
    }

    /// <summary>The project slug of a path under <c>projects/&lt;slug&gt;/</c>, or null for any other path (including a bare <c>projects/&lt;slug&gt;.md</c>).</summary>
    public static string? ProjectSlugOf(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 3 && string.Equals(parts[0], _projectsFolder, StringComparison.Ordinal) ? parts[1] : null;
    }

    private static void AddSlug(HashSet<string> slugs, string? path)
    {
        if (ProjectSlugOf(path) is { } slug)
        {
            slugs.Add(slug);
        }
    }
}
