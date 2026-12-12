using System.Runtime.CompilerServices;
using Bazaar.Contracts.Gateway;
using Bazaar.Erasure.Abstractions;
using Bazaar.Server.Constellation.Memory.Notes;
using Bazaar.Server.Constellation.Memory.Retrieval;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Constellation.Memory.Trust;
using Bazaar.Server.Constellation.Memory.Write;
using Bazaar.Server.Gateway;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.Vault.Access;
using Bazaar.Server.WorkLife;

namespace Bazaar.Server.Constellation.MemoryInbox.Tests;

internal sealed class FakeVault : IMemoryVault
{
    private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, string> Files => _files;

    public int Commits { get; private set; }

    public bool FailCommits { get; set; }

    public List<string> Trailers { get; } = [];

    public void Seed(string path, string text) => _files[path] = text;

    public Task<MemoryCommitResult> CommitAsync(MemoryBatch batch, CancellationToken ct)
    {
        if (FailCommits)
        {
            return Task.FromResult(MemoryCommitResult.Failure("down"));
        }

        foreach (var item in batch.Items)
        {
            _files[item.Path] = item.Content;
        }

        Trailers.Add(batch.ValidationSummary);
        Commits++;
        return Task.FromResult(MemoryCommitResult.Success("fake-" + Commits));
    }

    public Task<string?> ReadNoteAsync(VaultPath path, CancellationToken ct) =>
        Task.FromResult(_files.TryGetValue(path.Value, out var text) ? text : null);

    public Task<IReadOnlyList<VaultPath>> ListAsync(string areaPrefix, CancellationToken ct)
    {
        IReadOnlyList<VaultPath> paths = [.. _files.Keys.Where(k => k.StartsWith(areaPrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal).Select(VaultPath.Parse)];
        return Task.FromResult(paths);
    }

    public Task<IReadOnlyList<RankedHit>> SearchLexicalAsync(string queryText, string areaPrefix, int maxCandidates, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RankedHit>>([]);

    public Task<VaultPath?> FindNoteByIdAsync(string noteId, CancellationToken ct) => Task.FromResult<VaultPath?>(null);
}

internal sealed class FakeHomePoster : IAgentHomeGcPoster
{
    public List<(Guid Agent, string Key, string Text)> Posts { get; } = [];

    public Task<HomeGcPostOutcome> PostAsync(Guid agentId, string clientMessageId, string text, CancellationToken ct)
    {
        Posts.Add((agentId, clientMessageId, text));
        return Task.FromResult(HomeGcPostOutcome.Posted);
    }
}

internal sealed class FakeStore : IMemoryInboxStore
{
    public List<InboxItem> Items { get; } = [];

    public Task AddAsync(IReadOnlyList<InboxItem> items, CancellationToken ct)
    {
        Items.AddRange(items);
        return Task.CompletedTask;
    }

    public Task<InboxItem?> GetAsync(Guid id, CancellationToken ct) => Task.FromResult(Items.FirstOrDefault(i => i.Id == id));

    public Task<IReadOnlyList<InboxItem>> ListAsync(string? agentId, InboxStatus? status, int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<InboxItem>>([.. Items.Where(i => (agentId is null || i.AgentId == agentId) && (status is null || i.Status == status)).Take(limit)]);

    public Task<int> CountPendingAsync(string agentId, CancellationToken ct) =>
        Task.FromResult(Items.Count(i => i.AgentId == agentId && i.Status == InboxStatus.Pending));

    public Task<DateTimeOffset?> NewestAsync(string agentId, CancellationToken ct) =>
        Task.FromResult(Items.Where(i => i.AgentId == agentId).Select(i => (DateTimeOffset?)i.CreatedAt).OrderByDescending(x => x).FirstOrDefault());

    public Task<bool> TryDecideAsync(Guid id, InboxStatus status, string decidedBy, string? note, DateTimeOffset at, CancellationToken ct)
    {
        var index = Items.FindIndex(i => i.Id == id && i.Status == InboxStatus.Pending);
        if (index < 0)
        {
            return Task.FromResult(false);
        }

        Items[index] = Items[index] with { Status = status, DecidedBy = decidedBy, DecidedAt = at, DecisionNote = note };
        return Task.FromResult(true);
    }

    public Task<int> ExpireAsync(DateTimeOffset olderThan, DateTimeOffset at, CancellationToken ct)
    {
        var n = 0;
        for (var i = 0; i < Items.Count; i++)
        {
            if (Items[i].Status == InboxStatus.Pending && Items[i].CreatedAt < olderThan)
            {
                Items[i] = Items[i] with { Status = InboxStatus.Stale };
                n++;
            }
        }

        return Task.FromResult(n);
    }

    public Task<int> DeleteForAgentAsync(string agentId, IReadOnlyCollection<string>? paths, CancellationToken ct) =>
        Task.FromResult(Items.RemoveAll(i => i.AgentId == agentId && (paths is null || paths.Contains(i.TargetPath))));
}

internal sealed class ScriptedGateway(string reply) : IModelGateway
{
    public int Calls { get; private set; }

    public ModelRequest? Last { get; private set; }

    public Task<EmbeddingResult> EmbedAsync(EmbeddingRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

    public IAsyncEnumerable<ModelEvent> CallAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        Calls++;
        Last = request;
        return Play(cancellationToken);
    }

    private async IAsyncEnumerable<ModelEvent> Play([EnumeratorCancellation] CancellationToken ct)
    {
        yield return new ModelEvent.TextDelta(reply);
        yield return new ModelEvent.Done(StopReason.EndTurn, "test");
        await Task.CompletedTask;
    }
}

internal sealed class FakeHolds(params ActiveLegalHold[] holds) : ILegalHoldScopeReader
{
    public Task<IReadOnlyList<ActiveLegalHold>> ListActiveAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ActiveLegalHold>>(holds);
}

internal static class Notes
{
    public static readonly Guid Agent = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public static string Text(MemoryKind kind, string id, string title, string body, long version = 1, MemoryTier tier = MemoryTier.AgentVerified)
    {
        var note = new MemoryNote(id, MemoryNoteTypes.TypeFor(kind), title, null, kind, MemoryNoteStatus.Active, version, tier, ContentTrust.Agent, false, null, [], [], null, []);
        return NoteDocument.Create(note, body).Serialize();
    }

    public static string Semantic(string slug) => $"agents/{Agent:D}/memory/semantic/{slug}.md";

    public static string Episode(string date, string id) => $"agents/{Agent:D}/memory/episodes/{date}/{id}.md";
}
