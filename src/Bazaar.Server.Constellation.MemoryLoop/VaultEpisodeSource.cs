using Bazaar.Server.Constellation.Memory.Consolidation;
using Bazaar.Server.Constellation.Memory.Notes;
using Bazaar.Server.Constellation.Memory.Tools;

namespace Bazaar.Server.Constellation.MemoryLoop;

/// <summary>
/// The consolidation runner's episodes, read from the Vault (docs/design/08-memory-system.md section 7.1). Episodes are the notes under
/// <c>agents/&lt;agent&gt;/memory/episodes/</c>; the consumed marker is the agent's <see cref="IConsolidationCursor"/>, the greatest episode id a
/// completed run has consumed. Note ids are ULIDs, so id order is time order. A run reads the oldest unconsumed episodes first, at most
/// <paramref name="maxEpisodes"/>, so a backlog drains over several runs. A file that does not parse as a note is skipped. This source never edits
/// or deletes an episode.
/// </summary>
public sealed class VaultEpisodeSource(IMemoryVault vault, IConsolidationCursor cursor, int maxEpisodes) : IEpisodeSource
{
    private const int _ulidLength = 26;

    /// <inheritdoc />
    public async Task<IReadOnlyList<EpisodeNote>> ReadSinceLastRunAsync(string agentId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(agentId);
        var after = await cursor.GetAsync(agentId, ct).ConfigureAwait(false);
        var files = await vault.ListAsync(Prefix(agentId), ct).ConfigureAwait(false);

        var candidates = files
            .Where(path => path.Value.EndsWith(".md", StringComparison.Ordinal))
            .Select(path => (Path: path, Id: Path.GetFileNameWithoutExtension(path.Value)))
            .Where(f => f.Id.Length == _ulidLength && (after is null || string.CompareOrdinal(f.Id, after) > 0))
            .OrderBy(f => f.Id, StringComparer.Ordinal)
            .Take(Math.Max(1, maxEpisodes))
            .ToList();

        var episodes = new List<EpisodeNote>(candidates.Count);
        foreach (var (path, id) in candidates)
        {
            var text = await vault.ReadNoteAsync(path, ct).ConfigureAwait(false);
            if (text is null)
            {
                continue;
            }

            var parsed = NoteDocument.Parse(text);
            if (parsed.Document is not { } document || document.Note.Kind != MemoryKind.Episodic)
            {
                continue;
            }

            var note = document.Note;
            episodes.Add(new EpisodeNote(note.Id.Length == 0 ? id : note.Id, path.Value, text, note.Trust, note.SourceTrust));
        }

        return episodes;
    }

    /// <inheritdoc />
    public async Task MarkConsumedAsync(string agentId, IReadOnlyList<string> episodeIds, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(agentId);
        ArgumentNullException.ThrowIfNull(episodeIds);
        if (episodeIds.Count == 0)
        {
            return;
        }

        var greatest = episodeIds.Max(StringComparer.Ordinal)!;
        await cursor.AdvanceAsync(agentId, greatest, ct).ConfigureAwait(false);
    }

    private static string Prefix(string agentId) => "agents/" + agentId + "/memory/episodes/";
}
