using System.Globalization;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Constellation.Memory.Notes;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Constellation.Memory.Trust;
using Bazaar.Server.Constellation.Memory.Write;
using Bazaar.Server.Vault.Access;
using Bazaar.Server.WorkLife;

namespace Bazaar.Server.Constellation.MemoryInbox;

/// <summary>What a decision did.</summary>
public enum InboxDecisionOutcome
{
    /// <summary>Done.</summary>
    Done,

    /// <summary>No such item.</summary>
    NotFound,

    /// <summary>The item was not pending.</summary>
    NotPending,

    /// <summary>The base moved or the text is unusable; the item is now stale and nothing was written.</summary>
    Stale,

    /// <summary>The Vault commit failed; the item is still pending.</summary>
    CommitFailed,
}

/// <summary>
/// The owner's review of held memory candidates (docs/design/08-memory-system.md section 7.4). Promote writes the held note through the memory batch sink
/// at the tier the owner picks; reject writes nothing. Every decision, and every arrival of new items, is said as a message in the agent's home GC.
/// </summary>
public sealed class InboxService(
    IMemoryInboxStore store,
    IMemoryVault vault,
    IAgentHomeGcPoster poster,
    IAuditLog? audit,
    TimeProvider time)
{
    private const int _titleChars = 80;

    /// <summary>Promotes an item to <paramref name="tier"/> (T2 or T3).</summary>
    public async Task<InboxDecisionOutcome> PromoteAsync(Guid id, MemoryTier tier, string ownerId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(ownerId);
        if (tier is not (MemoryTier.AgentVerified or MemoryTier.OwnerPromoted))
        {
            throw new ArgumentOutOfRangeException(nameof(tier), tier, "A promotion goes to T2 or T3.");
        }

        var item = await store.GetAsync(id, ct).ConfigureAwait(false);
        if (item is null)
        {
            return InboxDecisionOutcome.NotFound;
        }

        if (item.Status != InboxStatus.Pending)
        {
            return InboxDecisionOutcome.NotPending;
        }

        var at = time.GetUtcNow();
        var parsed = NoteDocument.Parse(item.NoteText);
        var area = "agents/" + item.AgentId + "/memory/";
        if (!parsed.IsSuccess || !item.TargetPath.StartsWith(area, StringComparison.Ordinal) || !await BaseHoldsAsync(item, ct).ConfigureAwait(false))
        {
            await store.TryDecideAsync(id, InboxStatus.Stale, "system", "base moved or text unusable", at, ct).ConfigureAwait(false);
            await SayDecisionAsync(item, "stale", "the note it was based on changed, so nothing was written", ct).ConfigureAwait(false);
            return InboxDecisionOutcome.Stale;
        }

        var document = parsed.Document!;
        var note = document.Note with { Trust = tier, Tainted = false };
        var text = document.WithNote(note).Serialize();
        var label = tier == MemoryTier.OwnerPromoted ? "T3" : "T2";
        var batch = MemoryBatch.Create(item.AgentId, [new MemoryWriteItem(Guid.NewGuid(), item.TargetPath, text, null, null, $"inbox: promoted by owner {ownerId} to {label}")]);
        var commit = await vault.CommitAsync(batch, ct).ConfigureAwait(false);
        if (!commit.Succeeded)
        {
            return InboxDecisionOutcome.CommitFailed;
        }

        await store.TryDecideAsync(id, InboxStatus.Promoted, "owner:" + ownerId, label, at, ct).ConfigureAwait(false);
        await AuditAsync("memory.inbox_promoted", $"{{\"item\":\"{id:D}\",\"agent\":\"{item.AgentId}\",\"tier\":\"{label}\",\"commit\":\"{commit.CommitSha}\"}}", ownerId, at, ct).ConfigureAwait(false);
        await SayDecisionAsync(item, "promoted", $"the owner promoted it to {label}", ct).ConfigureAwait(false);
        return InboxDecisionOutcome.Done;
    }

    /// <summary>Rejects an item with the owner's reason. Nothing is written.</summary>
    public async Task<InboxDecisionOutcome> RejectAsync(Guid id, string? reason, string ownerId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(ownerId);
        var item = await store.GetAsync(id, ct).ConfigureAwait(false);
        if (item is null)
        {
            return InboxDecisionOutcome.NotFound;
        }

        var at = time.GetUtcNow();
        var note = Clip(reason, 400);
        if (!await store.TryDecideAsync(id, InboxStatus.Rejected, "owner:" + ownerId, note, at, ct).ConfigureAwait(false))
        {
            return InboxDecisionOutcome.NotPending;
        }

        await AuditAsync("memory.inbox_rejected", $"{{\"item\":\"{id:D}\",\"agent\":\"{item.AgentId}\"}}", ownerId, at, ct).ConfigureAwait(false);
        await SayDecisionAsync(item, "rejected", note is { Length: > 0 } ? "the owner rejected it: \"" + note + "\"" : "the owner rejected it", ct).ConfigureAwait(false);
        return InboxDecisionOutcome.Done;
    }

    /// <summary>Adds new items and says so in the agent's home GC: how many, and each op, kind and quoted title.</summary>
    public async Task AddAndAnnounceAsync(Guid agentId, string runId, IReadOnlyList<InboxItem> items, CancellationToken ct)
    {
        if (items.Count == 0)
        {
            return;
        }

        await store.AddAsync(items, ct).ConfigureAwait(false);
        var lines = items.Select(i => $"- {i.Op.ToString().ToLowerInvariant()} ({(i.Kind == InboxKind.FailureLesson ? "failure lesson" : "patch")}): \"{Clip(i.Title, _titleChars)}\"").ToArray();
        var text = string.Create(CultureInfo.InvariantCulture, $"Memory inbox: {items.Count} candidate(s) from the dreaming pass await the owner's review. Nothing was written to memory. Titles are quoted data.\n")
            + string.Join('\n', lines);
        await PostAsync(agentId, $"inbox:{agentId:D}:{runId}", text, ct).ConfigureAwait(false);
    }

    /// <summary>Marks pending items older than <paramref name="expireDays"/> as stale.</summary>
    public Task<int> ExpireAsync(int expireDays, CancellationToken ct) =>
        store.ExpireAsync(time.GetUtcNow().AddDays(-expireDays), time.GetUtcNow(), ct);

    /// <summary>A short quoted-data form of model text: one line, clipped.</summary>
    internal static string Clip(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var one = string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Replace('"', '\'');
        return one.Length <= max ? one : one[..max] + "...";
    }

    private async Task<bool> BaseHoldsAsync(InboxItem item, CancellationToken ct)
    {
        if (!VaultPath.TryParse(item.TargetPath, out var path))
        {
            return false;
        }

        var current = await vault.ReadNoteAsync(path, ct).ConfigureAwait(false);
        if (item.Op == InboxOp.Create)
        {
            return current is null;
        }

        var parsed = current is null ? null : NoteDocument.Parse(current);
        return parsed is { IsSuccess: true } && item.BaseVersion == parsed.Document!.Note.Version;
    }

    private Task SayDecisionAsync(InboxItem item, string status, string what, CancellationToken ct) =>
        Guid.TryParse(item.AgentId, out var agent)
            ? PostAsync(agent, $"inbox:{item.Id:D}:{status}", $"Memory inbox: the candidate \"{Clip(item.Title, _titleChars)}\" is {status}: {what}.", ct)
            : Task.CompletedTask;

    private async Task PostAsync(Guid agentId, string key, string text, CancellationToken ct)
    {
        try
        {
            var outcome = await poster.PostAsync(agentId, key, text, ct).ConfigureAwait(false);
            if (outcome == HomeGcPostOutcome.Failed)
            {
                await poster.PostAsync(agentId, key, text, ct).ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // A message that cannot be posted never undoes the decision it describes.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            // The status change is recorded; the home GC may be archived.
        }
    }

    private async Task AuditAsync(string kind, string payload, string ownerId, DateTimeOffset at, CancellationToken ct)
    {
        if (audit is not null)
        {
            await audit.AppendAsync(new AuditEntry(at, "memory-inbox", kind, payload, "owner:" + ownerId), ct).ConfigureAwait(false);
        }
    }
}
