using Bazaar.RyuseiFuda.Kanban;

namespace Bazaar.RyuseiFuda.ForgeLines.Tests;

public sealed class ForgeLinesTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private static readonly Guid _gc = Guid.NewGuid();
    private static readonly Guid _owner = Guid.NewGuid();

    [Fact]
    public async Task A_draft_pr_from_a_card_branch_says_so_in_the_cards_chat()
    {
        var (cards, poster, id) = Setup();
        await new ForgeDraftPrLine(cards, poster).OnDraftPrAsync(_owner.ToString("D"), "agent/" + id.ToString("N"), 7, "https://forge.test/acme/sample/pull/7", _ct);
        var post = Assert.Single(poster.Posts);
        Assert.Equal(_gc, post.Gc);
        Assert.Equal($"forge:opened:{id:D}:7", post.Key);
        Assert.Contains("acme/sample#7", post.Text);
        Assert.Contains("Fix the thing", post.Text);
    }

    [Theory]
    [InlineData("main")]
    [InlineData("agent/not-a-card")]
    public async Task Another_branch_says_nothing(string branch)
    {
        var (cards, poster, _) = Setup();
        await new ForgeDraftPrLine(cards, poster).OnDraftPrAsync(_owner.ToString("D"), branch, 7, "https://forge.test/acme/sample/pull/7", _ct);
        Assert.Empty(poster.Posts);
    }

    [Fact]
    public async Task Entering_review_asks_for_review_and_names_the_pr()
    {
        var (cards, poster, id) = Setup();
        cards.Links.Add("acme/sample#7");
        await new ForgeTransitionLines(cards, poster).OnTransitionAsync(new KanbanTransitionNotice(id, _gc, "Fix the thing", "in_progress", "review", null, 5), _ct);
        var post = Assert.Single(poster.Posts);
        Assert.Equal($"forge:review:{id:D}:5", post.Key);
        Assert.Contains("Review requested", post.Text);
        Assert.Contains("acme/sample#7", post.Text);
    }

    [Fact]
    public async Task Done_by_a_merged_pr_says_which_pr_merged()
    {
        var (cards, poster, id) = Setup();
        await new ForgeTransitionLines(cards, poster).OnTransitionAsync(new KanbanTransitionNotice(id, _gc, "Fix the thing", "review", "done", "pull request merged: acme/sample#7", 6), _ct);
        var post = Assert.Single(poster.Posts);
        Assert.Equal($"forge:merged:{id:D}:6", post.Key);
        Assert.Contains("acme/sample#7 was merged", post.Text);
    }

    [Theory]
    [InlineData("in_progress", "review-by-hand")]
    [InlineData("done", "owner accepted")]
    [InlineData("ready", null)]
    public async Task Other_moves_say_nothing(string to, string? reason)
    {
        var (cards, poster, id) = Setup();
        await new ForgeTransitionLines(cards, poster).OnTransitionAsync(new KanbanTransitionNotice(id, _gc, "Fix the thing", "backlog", to, reason, 1), _ct);
        Assert.Empty(poster.Posts);
    }

    private static (FakeCards Cards, FakePoster Poster, Guid Id) Setup()
    {
        var id = Guid.NewGuid();
        return (new FakeCards(new ForgeLineCard(id, "Fix the thing", _gc, _owner, 3)), new FakePoster(), id);
    }

    private sealed class FakeCards(ForgeLineCard card) : IForgeLineCards
    {
        public List<string> Links { get; } = [];

        public Task<ForgeLineCard?> FindAsync(Guid taskId, CancellationToken ct) => Task.FromResult<ForgeLineCard?>(taskId == card.Id ? card : null);

        public Task<IReadOnlyList<string>> PrLinksAsync(Guid taskId, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(Links);
    }

    private sealed class FakePoster : IForgeLinePoster
    {
        public List<(Guid Gc, Guid Seal, string Key, string Text)> Posts { get; } = [];

        public Task PostAsync(Guid gcId, Guid sealAsAgentId, string key, string text, CancellationToken ct)
        {
            Posts.Add((gcId, sealAsAgentId, key, text));
            return Task.CompletedTask;
        }
    }
}
