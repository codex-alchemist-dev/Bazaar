using Bazaar.Server.Constellation.Memory.Consolidation.Fakes;
using Bazaar.Server.Constellation.Memory.Notes;

namespace Bazaar.Server.Constellation.MemoryLoop.Tests;

public sealed class EpisodeSourceTests
{
    private static readonly Guid _agent = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    private static string Episode(string id) => Notes.Text(MemoryKind.Episodic, id, "Turn ended", "Tools: none.");

    private static (VaultEpisodeSource Source, InMemoryConsolidationCursor Cursor, FakeVault Vault) Make(int max = 200)
    {
        var vault = new FakeVault();
        var cursor = new InMemoryConsolidationCursor();
        return (new VaultEpisodeSource(vault, cursor, max), cursor, vault);
    }

    [Fact]
    public async Task Returns_unconsumed_episodes_oldest_first()
    {
        var (source, _, vault) = Make();
        vault.Seed(Notes.EpisodePath(_agent, Notes.Ulid2), Episode(Notes.Ulid2));
        vault.Seed(Notes.EpisodePath(_agent, Notes.Ulid1), Episode(Notes.Ulid1));

        var episodes = await source.ReadSinceLastRunAsync(_agent.ToString("D"), TestContext.Current.CancellationToken);

        Assert.Equal([Notes.Ulid1, Notes.Ulid2], episodes.Select(e => e.Id));
    }

    [Fact]
    public async Task Marking_consumed_moves_the_cursor_so_the_next_read_returns_only_newer_episodes()
    {
        var (source, _, vault) = Make();
        var ct = TestContext.Current.CancellationToken;
        vault.Seed(Notes.EpisodePath(_agent, Notes.Ulid1), Episode(Notes.Ulid1));
        vault.Seed(Notes.EpisodePath(_agent, Notes.Ulid2), Episode(Notes.Ulid2));

        await source.MarkConsumedAsync(_agent.ToString("D"), [Notes.Ulid1, Notes.Ulid2], ct);
        vault.Seed(Notes.EpisodePath(_agent, Notes.Ulid3), Episode(Notes.Ulid3));

        var episodes = await source.ReadSinceLastRunAsync(_agent.ToString("D"), ct);
        Assert.Equal([Notes.Ulid3], episodes.Select(e => e.Id));
    }

    [Fact]
    public async Task A_run_that_is_not_marked_leaves_its_episodes_for_the_next_read()
    {
        var (source, _, vault) = Make();
        var ct = TestContext.Current.CancellationToken;
        vault.Seed(Notes.EpisodePath(_agent, Notes.Ulid1), Episode(Notes.Ulid1));

        Assert.Single(await source.ReadSinceLastRunAsync(_agent.ToString("D"), ct));
        Assert.Single(await source.ReadSinceLastRunAsync(_agent.ToString("D"), ct));
    }

    [Fact]
    public async Task The_cursor_never_moves_back()
    {
        var (source, cursor, _) = Make();
        var ct = TestContext.Current.CancellationToken;

        await source.MarkConsumedAsync(_agent.ToString("D"), [Notes.Ulid3], ct);
        await source.MarkConsumedAsync(_agent.ToString("D"), [Notes.Ulid1], ct);

        Assert.Equal(Notes.Ulid3, await cursor.GetAsync(_agent.ToString("D"), ct));
    }

    [Fact]
    public async Task A_read_is_capped_and_takes_the_oldest_so_a_backlog_drains_in_order()
    {
        var (source, _, vault) = Make(max: 2);
        foreach (var id in new[] { Notes.Ulid1, Notes.Ulid2, Notes.Ulid3 })
        {
            vault.Seed(Notes.EpisodePath(_agent, id), Episode(id));
        }

        var episodes = await source.ReadSinceLastRunAsync(_agent.ToString("D"), TestContext.Current.CancellationToken);

        Assert.Equal([Notes.Ulid1, Notes.Ulid2], episodes.Select(e => e.Id));
    }

    [Fact]
    public async Task Files_that_are_not_episode_notes_are_skipped()
    {
        var (source, _, vault) = Make();
        vault.Seed(Notes.EpisodePath(_agent, Notes.Ulid1), "not a note");
        vault.Seed(Notes.EpisodePath(_agent, Notes.Ulid2), Notes.Text(MemoryKind.Semantic, Notes.Ulid2, "A fact", "body"));
        vault.Seed($"agents/{_agent:D}/memory/episodes/2026-12-01/readme.md", Episode(Notes.Ulid3));

        var episodes = await source.ReadSinceLastRunAsync(_agent.ToString("D"), TestContext.Current.CancellationToken);

        Assert.Empty(episodes);
    }

    [Fact]
    public async Task Another_agents_episodes_are_not_read()
    {
        var (source, _, vault) = Make();
        var other = Guid.Parse("00000000-0000-0000-0000-0000000000a2");
        vault.Seed(Notes.EpisodePath(other, Notes.Ulid1), Episode(Notes.Ulid1));

        Assert.Empty(await source.ReadSinceLastRunAsync(_agent.ToString("D"), TestContext.Current.CancellationToken));
    }
}
