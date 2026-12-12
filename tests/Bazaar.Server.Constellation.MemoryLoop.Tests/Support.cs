using System.Runtime.CompilerServices;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Constellation.Memory.Notes;
using Bazaar.Server.Constellation.Memory.Retrieval;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Constellation.Memory.Trust;
using Bazaar.Server.Constellation.Memory.Write;
using Bazaar.Server.Gateway;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.Vault.Access;
using Bazaar.Server.WorkLife;

namespace Bazaar.Server.Constellation.MemoryLoop.Tests;

/// <summary>A Vault fake: files in a dictionary, one commit per batch.</summary>
internal sealed class FakeVault : IMemoryVault
{
    private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, string> Files => _files;

    public int Commits { get; private set; }

    public void Seed(string path, string text) => _files[path] = text;

    public Task<MemoryCommitResult> CommitAsync(MemoryBatch batch, CancellationToken ct)
    {
        foreach (var item in batch.Items)
        {
            _files[item.Path] = item.Content;
        }

        Commits++;
        return Task.FromResult(MemoryCommitResult.Success("fake-" + Commits));
    }

    public Task<string?> ReadNoteAsync(VaultPath path, CancellationToken ct) =>
        Task.FromResult(_files.TryGetValue(path.Value, out var text) ? text : null);

    public Task<IReadOnlyList<VaultPath>> ListAsync(string areaPrefix, CancellationToken ct)
    {
        IReadOnlyList<VaultPath> paths = _files.Keys
            .Where(k => k.StartsWith(areaPrefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(VaultPath.Parse)
            .ToList();
        return Task.FromResult(paths);
    }

    public Task<IReadOnlyList<RankedHit>> SearchLexicalAsync(string queryText, string areaPrefix, int maxCandidates, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RankedHit>>([]);

    public Task<VaultPath?> FindNoteByIdAsync(string noteId, CancellationToken ct) => Task.FromResult<VaultPath?>(null);
}

/// <summary>Posts into a list, with a scripted outcome.</summary>
internal sealed class FakeHomePoster : IAgentHomeGcPoster
{
    public List<(Guid Agent, string Key, string Text)> Posts { get; } = [];

    public Queue<HomeGcPostOutcome> Outcomes { get; } = new();

    public Task<HomeGcPostOutcome> PostAsync(Guid agentId, string clientMessageId, string text, CancellationToken ct)
    {
        Posts.Add((agentId, clientMessageId, text));
        return Task.FromResult(Outcomes.Count > 0 ? Outcomes.Dequeue() : HomeGcPostOutcome.Posted);
    }
}

/// <summary>A gateway that replays one scripted reply.</summary>
internal sealed class ScriptedGateway(params ModelEvent[] events) : IModelGateway
{
    public int Calls { get; private set; }

    public Task<EmbeddingResult> EmbedAsync(EmbeddingRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public IAsyncEnumerable<ModelEvent> CallAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        Calls++;
        return Play(cancellationToken);
    }

    private async IAsyncEnumerable<ModelEvent> Play([EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var e in events)
        {
            ct.ThrowIfCancellationRequested();
            yield return e;
        }

        await Task.CompletedTask;
    }
}

internal static class Notes
{
    public const string Ulid1 = "01JAAAAAAAAAAAAAAAAAAAAAA1";
    public const string Ulid2 = "01JAAAAAAAAAAAAAAAAAAAAAA2";
    public const string Ulid3 = "01JAAAAAAAAAAAAAAAAAAAAAA3";

    public static string Text(MemoryKind kind, string id, string title, string body, MemoryTier tier = MemoryTier.AgentVerified,
        MemoryNoteStatus status = MemoryNoteStatus.Active, IReadOnlyList<string>? derivedFrom = null)
    {
        var note = new MemoryNote(
            id, MemoryNoteTypes.TypeFor(kind), title, null, kind, status, 1, tier,
            tier == MemoryTier.UntrustedDerived ? ContentTrust.External : ContentTrust.Agent,
            tier == MemoryTier.UntrustedDerived, null, derivedFrom ?? [], [], null, []);
        if (status == MemoryNoteStatus.Deprecated)
        {
            note = note with { Deprecated = new MemoryDeprecation("old", "test", "2026-12-01T00:00:00Z") };
        }

        return NoteDocument.Create(note, body).Serialize();
    }

    public static string EpisodePath(Guid agent, string id) => $"agents/{agent:D}/memory/episodes/2026-12-01/{id}.md";

    public static string LessonPath(Guid agent, string slug) => $"agents/{agent:D}/memory/lessons/{slug}.md";

    public static string SemanticPath(Guid agent, string slug) => $"agents/{agent:D}/memory/semantic/{slug}.md";
}
