using Bazaar.RyuseiFuda.Orrery;
using Bazaar.Server.GitHub.Events;
using Bazaar.Server.GitHub.Ingress;

namespace Bazaar.Server.GitHub.Tests.Ingress;

/// <summary>Merged, closed and review-requested pull requests reach RyuseiFuda triggers (doc 38, closed predicate set).</summary>
public sealed class GitHubRyuseiEventSinkTests
{
    private const string _repo = "codex-alchemist-dev/Bazaar";
    private static readonly Guid _project = Guid.Parse("22222222-0000-4000-8000-000000000001");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("closed", true, RyuseiExternalEventKinds.PrMerged)]
    [InlineData("closed", false, RyuseiExternalEventKinds.PrClosed)]
    [InlineData("review_requested", false, RyuseiExternalEventKinds.PrReviewRequested)]
    public async Task A_mapped_pull_request_event_is_published_to_its_project(string action, bool merged, string kind)
    {
        var h = new Harness();

        await h.Sink.DeliverAsync(Delivery(Event(action, merged)), Ct);

        var published = Assert.Single(h.Ryusei.Events);
        Assert.Equal((kind, _project, "{\"pr\":42}"), (published.Kind, published.ProjectId, published.PayloadJson));
        Assert.Equal(1, h.Inner.Delivered);
    }

    [Theory]
    [InlineData("opened")]
    [InlineData("synchronize")]
    [InlineData("labeled")]
    public async Task Other_actions_publish_nothing(string action)
    {
        var h = new Harness();
        await h.Sink.DeliverAsync(Delivery(Event(action, false)), Ct);
        Assert.Empty(h.Ryusei.Events);
    }

    [Fact]
    public async Task An_older_event_and_a_non_pull_request_event_publish_nothing()
    {
        var h = new Harness();
        await h.Sink.DeliverAsync(Delivery(Event("closed", true), apply: false), Ct);
        await h.Sink.DeliverAsync(Delivery(Event("closed", true) with { EventName = "issues" }), Ct);
        Assert.Empty(h.Ryusei.Events);
    }

    [Fact]
    public async Task A_repository_with_no_project_publishes_nothing_and_matching_ignores_case()
    {
        var unmapped = new Harness(new GitHubRyuseiOptions());
        await unmapped.Sink.DeliverAsync(Delivery(Event("closed", true)), Ct);
        Assert.Empty(unmapped.Ryusei.Events);

        var cased = new Harness();
        await cased.Sink.DeliverAsync(Delivery(Event("closed", true) with { RepoFullName = "Codex-Alchemist-Dev/BAZAAR" }), Ct);
        Assert.Single(cased.Ryusei.Events);
    }

    [Fact]
    public async Task A_failing_publish_never_fails_the_delivery()
    {
        var h = new Harness { Fail = true };

        await h.Sink.DeliverAsync(Delivery(Event("closed", true)), Ct);

        Assert.Equal(1, h.Inner.Delivered);
    }

    [Fact]
    public async Task A_failing_inner_sink_propagates_and_publishes_nothing()
    {
        var h = new Harness { InnerFails = true };

        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Sink.DeliverAsync(Delivery(Event("closed", true)), Ct));

        Assert.Empty(h.Ryusei.Events);
    }

    private static GitHubEventDelivery Delivery(GitHubEvent e, bool apply = true) => new(e, "github:test", apply, []);

    private static GitHubEvent Event(string action, bool merged) => new()
    {
        Source = GitHubEventSource.Webhook,
        EventName = "pull_request",
        Action = action,
        EventId = "evt-1",
        RepoNodeId = "R_1",
        PrNodeId = "PR_1",
        AuthorLogin = "agent-bot",
        AuthorAssociation = "MEMBER",
        UpdatedAt = DateTimeOffset.Parse("2026-11-30T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
        Number = 42,
        Merged = merged,
        RepoFullName = _repo,
    };

    private sealed class Harness(GitHubRyuseiOptions? options = null)
    {
        public bool Fail { get; init; }

        public bool InnerFails { get; init; }

        public Inner Inner => field ??= new() { Fail = InnerFails };

        public Recording Ryusei => field ??= new() { Fail = Fail };

        public GitHubRyuseiEventSink Sink => field ??= new(Inner, () => Ryusei, options ?? new GitHubRyuseiOptions { RepositoryProjects = { [_repo] = _project } });
    }

    private sealed class Inner : IGitHubEventSink
    {
        public int Delivered { get; private set; }

        public bool Fail { get; init; }

        public Task DeliverAsync(GitHubEventDelivery delivery, CancellationToken cancellationToken)
        {
            if (Fail)
            {
                throw new InvalidOperationException("inner");
            }

            Delivered++;
            return Task.CompletedTask;
        }
    }

    private sealed class Recording : IRyuseiExternalEventSink
    {
        public List<RyuseiExternalEvent> Events { get; } = [];

        public bool Fail { get; init; }

        public Task<int> PublishAsync(RyuseiExternalEvent evt, CancellationToken ct)
        {
            if (Fail)
            {
                throw new InvalidOperationException("ryusei");
            }

            Events.Add(evt);
            return Task.FromResult(1);
        }
    }
}
