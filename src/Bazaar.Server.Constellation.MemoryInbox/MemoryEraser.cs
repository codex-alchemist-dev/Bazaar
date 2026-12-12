using System.Globalization;
using Bazaar.Erasure.Abstractions;
using Bazaar.Server.Constellation.Memory.Notes;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Constellation.Memory.Trust;
using Bazaar.Server.Constellation.Memory.Write;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.WorkLife;

namespace Bazaar.Server.Constellation.MemoryInbox;

/// <summary>An erase order: exactly one selector.</summary>
public sealed record EraseOrder(Guid AgentId, IReadOnlyList<string>? Paths, DateOnly? EpisodesBefore, bool All);

/// <summary>How an erase order ended.</summary>
public enum EraseStatus
{
    /// <summary>The notes were replaced by tombstones.</summary>
    Erased,

    /// <summary>The selector is not exactly one of paths, episodesBefore, all, or names a path outside the agent's own area.</summary>
    BadOrder,

    /// <summary>A legal hold covers memory (or the hold list cannot be read), so nothing was changed.</summary>
    Held,

    /// <summary>More notes than the cap; nothing was changed.</summary>
    TooMany,

    /// <summary>The Vault commit failed; nothing was changed.</summary>
    CommitFailed,
}

/// <summary>The result of an erase order.</summary>
public sealed record EraseResult(EraseStatus Status, int Notes, int InboxItems, int Skipped, string? CommitSha, string? Detail);

/// <summary>
/// The owner-ordered tombstone erase of an agent's own memory notes (docs/design/08-memory-system.md section 7.6). It replaces each selected note by a
/// tombstone in one commit, deletes the agent's held inbox items for those paths, audits the order and says so in the agent's home GC. It never rewrites
/// git history: the earlier text stays in the Vault history until section 9's open question is answered, and the message says so.
/// </summary>
public sealed class MemoryEraser(
    IMemoryVault vault,
    IMemoryInboxStore store,
    IAgentHomeGcPoster poster,
    IAuditLog? audit,
    ILegalHoldScopeReader? holds,
    MemoryInboxOptions options,
    TimeProvider time)
{
    /// <summary>Runs the order for the owner.</summary>
    public async Task<EraseResult> EraseAsync(EraseOrder order, string ownerId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentException.ThrowIfNullOrEmpty(ownerId);
        var selectors = (order.Paths is { Count: > 0 } ? 1 : 0) + (order.EpisodesBefore is not null ? 1 : 0) + (order.All ? 1 : 0);
        var agent = order.AgentId.ToString("D");
        var area = "agents/" + agent + "/memory/";
        if (selectors != 1 || order.Paths is { } given && given.Any(p => !p.StartsWith(area, StringComparison.Ordinal)))
        {
            return new EraseResult(EraseStatus.BadOrder, 0, 0, 0, null, "Give exactly one of paths (inside the agent's own memory area), episodesBefore or all.");
        }

        if (await IsHeldAsync(ct).ConfigureAwait(false))
        {
            return new EraseResult(EraseStatus.Held, 0, 0, 0, null, "A legal hold covers memory, or the hold list could not be read.");
        }

        var selected = await SelectAsync(order, area, ct).ConfigureAwait(false);
        if (selected.Count > options.MaxEraseNotes)
        {
            return new EraseResult(EraseStatus.TooMany, selected.Count, 0, 0, null, $"The order names {selected.Count} notes; the cap is {options.MaxEraseNotes}. Narrow it or repeat it.");
        }

        var at = time.GetUtcNow();
        var items = new List<MemoryWriteItem>();
        var skipped = 0;
        foreach (var path in selected)
        {
            var text = await vault.ReadNoteAsync(path, ct).ConfigureAwait(false);
            var parsed = text is null ? null : NoteDocument.Parse(text);
            if (parsed is not { IsSuccess: true })
            {
                skipped++;
                continue;
            }

            var tombstone = Tombstone(parsed.Document!.Note, ownerId, at);
            items.Add(new MemoryWriteItem(Guid.NewGuid(), path.Value, tombstone, null, null, $"erase: ordered by owner {ownerId}"));
        }

        string? sha = null;
        if (items.Count > 0)
        {
            var commit = await vault.CommitAsync(MemoryBatch.Create(agent, items), ct).ConfigureAwait(false);
            if (!commit.Succeeded)
            {
                return new EraseResult(EraseStatus.CommitFailed, 0, 0, skipped, null, commit.FailureReason);
            }

            sha = commit.CommitSha;
        }

        var erasedPaths = items.Select(i => i.Path).ToArray();
        var removed = await store.DeleteForAgentAsync(agent, order.All ? null : erasedPaths, ct).ConfigureAwait(false);
        var orderId = Guid.NewGuid().ToString("N");
        if (audit is not null)
        {
            await audit.AppendAsync(
                new AuditEntry(at, "memory-erase", "memory.erased", $"{{\"agent\":\"{agent}\",\"notes\":{items.Count},\"inbox\":{removed},\"commit\":\"{sha}\"}}", "owner:" + ownerId),
                ct).ConfigureAwait(false);
        }

        var message = string.Create(
            CultureInfo.InvariantCulture,
            $"Memory erase: the owner ordered {items.Count} of my memory note(s) erased and {removed} held inbox candidate(s) removed. The notes are now tombstones. Residual risk: the earlier text is still in the Vault's git history until the history question (doc 08 section 9) is answered.");
        try
        {
            await poster.PostAsync(order.AgentId, $"erase:{agent}:{orderId}", message, ct).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The erase is committed; a message that cannot be posted is not worth undoing it.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            // The home GC may be archived.
        }

        return new EraseResult(EraseStatus.Erased, items.Count, removed, skipped, sha, null);
    }

    private async Task<bool> IsHeldAsync(CancellationToken ct)
    {
        if (holds is null)
        {
            return false;
        }

        try
        {
            var active = await holds.ListActiveAsync(ct).ConfigureAwait(false);
            return active.Any(h => h.ScopeKind is "company" || (h.ScopeKind is "category" && string.Equals(h.ScopeValue, "memory", StringComparison.OrdinalIgnoreCase)));
        }
#pragma warning disable CA1031 // Fail closed: a hold list that cannot be read blocks the erase.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return true;
        }
    }

    private async Task<IReadOnlyList<Bazaar.Server.Vault.Access.VaultPath>> SelectAsync(EraseOrder order, string area, CancellationToken ct)
    {
        if (order.Paths is { Count: > 0 } paths)
        {
            return [.. paths.Distinct(StringComparer.Ordinal).Select(p => Bazaar.Server.Vault.Access.VaultPath.TryParse(p, out var v) ? v : null).OfType<Bazaar.Server.Vault.Access.VaultPath>()];
        }

        if (order.EpisodesBefore is { } before)
        {
            var episodes = await vault.ListAsync(area + "episodes/", ct).ConfigureAwait(false);
            var cutoff = before.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var prefix = area + "episodes/";
            return [.. episodes.Where(p => string.CompareOrdinal(p.Value.AsSpan(prefix.Length, 10).ToString(), cutoff) < 0)];
        }

        return await vault.ListAsync(area, ct).ConfigureAwait(false);
    }

    private static string Tombstone(MemoryNote note, string ownerId, DateTimeOffset at)
    {
        var erased = note with
        {
            Title = "[erased]",
            Status = MemoryNoteStatus.Deprecated,
            Version = note.Version + 1,
            Trust = MemoryTier.Quarantined,
            SourceTrust = ContentTrust.System,
            Tainted = false,
            Origin = null,
            DerivedFrom = [],
            Subjects = [],
            Supersedes = [],
            Deprecated = new MemoryDeprecation("erased by owner order", "owner:" + ownerId, at.ToString("o", CultureInfo.InvariantCulture)),
        };
        return NoteDocument.Create(erased, "[erased]").Serialize();
    }
}
