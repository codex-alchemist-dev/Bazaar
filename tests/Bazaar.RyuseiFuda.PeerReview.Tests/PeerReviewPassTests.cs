namespace Bazaar.RyuseiFuda.PeerReview.Tests;

public sealed class PeerReviewPassTests
{
    private sealed class FakeWorld : IPeerReviewWorld
    {
        public readonly List<ReviewCard> Cards = [];
        public readonly Dictionary<Guid, List<ReviewerCandidate>> Reviewers = [];
        public readonly List<(Guid Card, Guid Reviewer, string Key)> Posted = [];
        public bool PostSucceeds = true;
        public IReadOnlyCollection<string>? RolesAsked;

        public Task<IReadOnlyList<ReviewCard>> ReadReviewCardsAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ReviewCard>>([.. Cards]);

        public Task<IReadOnlyList<ReviewerCandidate>> ReviewersAsync(ReviewCard card, IReadOnlyCollection<string> roles, bool addToChat, CancellationToken ct)
        {
            RolesAsked = roles;
            return Task.FromResult<IReadOnlyList<ReviewerCandidate>>(Reviewers.TryGetValue(card.TaskId, out var l) ? [.. l] : []);
        }

        public Task<bool> PostRequestAsync(ReviewCard card, ReviewerCandidate reviewer, string key, CancellationToken ct)
        {
            if (!PostSucceeds)
            {
                return Task.FromResult(false);
            }

            Posted.Add((card.TaskId, reviewer.AgentId, key));
            return Task.FromResult(true);
        }
    }

    private readonly FakeWorld _world = new();
    private readonly PeerReviewOptions _options = new() { Enabled = true };

    private ReviewCard Card(long version = 3, Guid? assignee = null, string[]? prs = null, string[]? commits = null)
    {
        var card = new ReviewCard(Guid.NewGuid(), Guid.NewGuid(), "Add parser", Guid.NewGuid(), assignee ?? Guid.NewGuid(), version, prs ?? [], commits ?? ["abcdef0123456789"]);
        _world.Cards.Add(card);
        return card;
    }

    [Fact]
    public async Task A_card_in_Review_with_a_reviewer_is_asked_once_with_the_card_version_in_the_key()
    {
        var card = Card();
        var reviewer = new ReviewerCandidate(Guid.NewGuid(), "Vera", true, 0);
        _world.Reviewers[card.TaskId] = [reviewer];
        using var pass = new PeerReviewPass(_world, _options);

        var first = await pass.RunAsync(TestContext.Current.CancellationToken);
        var second = await pass.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, first.Requested);
        Assert.Equal(0, second.Requested);
        var posted = Assert.Single(_world.Posted);
        Assert.Equal(PeerReviewKey.Build(card.TaskId, 3), posted.Key);
        Assert.Equal(reviewer.AgentId, posted.Reviewer);
        Assert.Equal(["Reviewer"], _world.RolesAsked);
    }

    [Fact]
    public async Task No_reviewer_means_no_message_and_a_retry_on_the_next_pass()
    {
        var card = Card();
        using var pass = new PeerReviewPass(_world, _options);

        var first = await pass.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new PeerReviewPassResult(0, 1, 0), first);

        _world.Reviewers[card.TaskId] = [new ReviewerCandidate(Guid.NewGuid(), "Vera", true, 0)];
        var second = await pass.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, second.Requested);
    }

    [Fact]
    public async Task A_failed_post_is_retried_and_a_new_card_version_asks_again()
    {
        var card = Card(version: 3);
        _world.Reviewers[card.TaskId] = [new ReviewerCandidate(Guid.NewGuid(), "Vera", true, 0)];
        using var pass = new PeerReviewPass(_world, _options);

        _world.PostSucceeds = false;
        Assert.Equal(0, (await pass.RunAsync(TestContext.Current.CancellationToken)).Requested);
        _world.PostSucceeds = true;
        Assert.Equal(1, (await pass.RunAsync(TestContext.Current.CancellationToken)).Requested);

        // The card is bounced and comes back to Review at a higher version: a new key, a new request.
        _world.Cards.Clear();
        _world.Cards.Add(card with { Version = 6 });
        Assert.Equal(1, (await pass.RunAsync(TestContext.Current.CancellationToken)).Requested);
        Assert.Equal([PeerReviewKey.Build(card.TaskId, 3), PeerReviewKey.Build(card.TaskId, 6)], _world.Posted.Select(p => p.Key));
    }

    [Fact]
    public async Task One_pass_posts_at_most_the_configured_number_of_requests()
    {
        _options.MaxRequestsPerPass = 2;
        for (var i = 0; i < 4; i++)
        {
            var c = Card();
            _world.Reviewers[c.TaskId] = [new ReviewerCandidate(Guid.NewGuid(), "Vera", true, 0)];
        }

        using var pass = new PeerReviewPass(_world, _options);
        Assert.Equal(2, (await pass.RunAsync(TestContext.Current.CancellationToken)).Requested);
        Assert.Equal(2, (await pass.RunAsync(TestContext.Current.CancellationToken)).Requested);
    }

    [Fact]
    public void A_member_of_the_chat_is_preferred_to_an_agent_that_would_have_to_be_added()
    {
        var outsider = new ReviewerCandidate(Guid.Parse("00000000-0000-0000-0000-000000000001"), "Out", true, 0, IsMember: false);
        var member = new ReviewerCandidate(Guid.Parse("00000000-0000-0000-0000-000000000009"), "In", false, 3);
        Assert.Equal(member, ReviewerChoice.Pick([outsider, member]));
        Assert.Equal(outsider, ReviewerChoice.Pick([outsider]));
    }

    [Fact]
    public void The_reviewer_that_can_wake_now_with_the_fewest_pending_items_wins()
    {
        var idle = new ReviewerCandidate(Guid.Parse("00000000-0000-0000-0000-000000000009"), "Idle", true, 0);
        var busy = new ReviewerCandidate(Guid.Parse("00000000-0000-0000-0000-000000000001"), "Busy", true, 5);
        var resting = new ReviewerCandidate(Guid.Parse("00000000-0000-0000-0000-000000000002"), "Resting", false, 0);
        Assert.Equal(idle, ReviewerChoice.Pick([resting, busy, idle]));
        Assert.Equal(busy, ReviewerChoice.Pick([resting, busy]));
        Assert.Equal(resting, ReviewerChoice.Pick([resting]));
        Assert.Null(ReviewerChoice.Pick([]));
    }

    [Fact]
    public void The_request_names_the_card_version_links_and_assignee_and_mentions_only_the_reviewer()
    {
        var card = new ReviewCard(Guid.NewGuid(), Guid.NewGuid(), "Add parser", Guid.NewGuid(), Guid.NewGuid(), 4, ["acme/repo#12"], ["abcdef0123456789"]);
        var reviewer = new ReviewerCandidate(Guid.NewGuid(), "Vera", true, 0);

        var parts = PeerReviewText.Request(card, reviewer, "Eli", "eli");

        var mention = Assert.IsType<Bazaar.Server.GcPing.MentionPart>(parts[0]);
        Assert.Equal(reviewer.AgentId, mention.PrincipalId);
        Assert.Single(parts.OfType<Bazaar.Server.GcPing.MentionPart>());
        var text = Assert.IsType<Bazaar.Server.GcPing.TextPart>(parts[1]).Value;
        Assert.Contains("\"Add parser\"", text, StringComparison.Ordinal);
        Assert.Contains("version 4", text, StringComparison.Ordinal);
        Assert.Contains("assignee Eli (handle eli)", text, StringComparison.Ordinal);
        Assert.Contains("PR acme/repo#12", text, StringComparison.Ordinal);
        Assert.Contains("commit abcdef012345", text, StringComparison.Ordinal);
        Assert.DoesNotContain("@", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Options_reject_values_that_cannot_work()
    {
        Assert.Throws<ArgumentException>(() => new PeerReviewOptions { PassInterval = TimeSpan.Zero }.Validate());
        Assert.Throws<ArgumentException>(() => new PeerReviewOptions { ReviewerRoles = [] }.Validate());
        Assert.Throws<ArgumentException>(() => new PeerReviewOptions { MaxRequestsPerPass = 0 }.Validate());
        new PeerReviewOptions().Validate();
    }
}
