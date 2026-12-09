using Bazaar.Server.GitHub.Events;
using Bazaar.Server.GitHub.Ingress;
using Bazaar.Server.Verification;

namespace Bazaar.Server.GitHub.Tests.Ingress;

/// <summary>Opened and updated pull requests reach server-side verification (doc 17, Verification).</summary>
public sealed class PullRequestVerificationEventSinkTests
{
    [Theory]
    [InlineData("opened")]
    [InlineData("synchronize")]
    [InlineData("reopened")]
    [InlineData("ready_for_review")]
    public async Task A_pull_request_event_triggers_verification_of_the_head_commit(string action)
    {
        var (sink, inner, trigger) = Build();

        await sink.DeliverAsync(Delivery(Event(action)), TestContext.Current.CancellationToken);

        var queued = Assert.Single(trigger.Events);
        Assert.Equal("codex-alchemist-dev/Bazaar", queued.RepoFullName);
        Assert.Equal("https://github.com/codex-alchemist-dev/Bazaar.git", queued.CloneLocation);
        Assert.Equal((42, "main", "abc123"), (queued.Number, queued.BaseRef, queued.HeadSha));
        Assert.Equal(["refs/pull/42/head"], queued.ExtraFetchRefs);
        Assert.Equal(1, inner.Delivered);
    }

    [Theory]
    [InlineData("closed")]
    [InlineData("labeled")]
    [InlineData("edited")]
    public async Task Other_actions_do_not_trigger_verification(string action)
    {
        var (sink, inner, trigger) = Build();

        await sink.DeliverAsync(Delivery(Event(action)), TestContext.Current.CancellationToken);

        Assert.Empty(trigger.Events);
        Assert.Equal(1, inner.Delivered);
    }

    [Fact]
    public async Task An_event_that_is_not_applied_or_has_no_head_commit_does_not_trigger_verification()
    {
        var (sink, _, trigger) = Build();

        await sink.DeliverAsync(Delivery(Event("opened"), apply: false), TestContext.Current.CancellationToken);
        await sink.DeliverAsync(Delivery(Event("opened") with { HeadSha = null }), TestContext.Current.CancellationToken);

        Assert.Empty(trigger.Events);
    }

    [Fact]
    public async Task The_clone_location_follows_the_configured_web_address()
    {
        var trigger = new RecordingTrigger();
        var sink = new PullRequestVerificationEventSink(new CountingSink(), trigger, new Uri("https://ghe.example.org/"));

        await sink.DeliverAsync(Delivery(Event("opened")), TestContext.Current.CancellationToken);

        Assert.Equal("https://ghe.example.org/codex-alchemist-dev/Bazaar.git", Assert.Single(trigger.Events).CloneLocation);
    }

    [Fact]
    public async Task A_failure_to_queue_propagates_so_the_event_is_delivered_again()
    {
        var (sink, _, trigger) = Build();
        trigger.Fail = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => sink.DeliverAsync(Delivery(Event("opened")), TestContext.Current.CancellationToken));
    }

    private static (PullRequestVerificationEventSink Sink, CountingSink Inner, RecordingTrigger Trigger) Build()
    {
        var inner = new CountingSink();
        var trigger = new RecordingTrigger();
        return (new PullRequestVerificationEventSink(inner, trigger), inner, trigger);
    }

    private static GitHubEventDelivery Delivery(GitHubEvent e, bool apply = true) => new(e, "github:test", apply, []);

    private static GitHubEvent Event(string action) => new()
    {
        Source = GitHubEventSource.Webhook,
        EventName = "pull_request",
        Action = action,
        EventId = "evt-1",
        RepoNodeId = "R_1",
        PrNodeId = "PR_1",
        HeadSha = "abc123",
        AuthorLogin = "agent-bot",
        AuthorAssociation = "MEMBER",
        UpdatedAt = DateTimeOffset.Parse("2026-11-30T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
        Number = 42,
        BaseRef = "main",
        HeadRef = "claude/thing",
        RepoFullName = "codex-alchemist-dev/Bazaar",
        PrState = "open",
    };

    private sealed class CountingSink : IGitHubEventSink
    {
        public int Delivered { get; private set; }

        public Task DeliverAsync(GitHubEventDelivery delivery, CancellationToken cancellationToken)
        {
            Delivered++;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingTrigger : IPullRequestVerificationTrigger
    {
        public List<PullRequestEvent> Events { get; } = [];

        public bool Fail { get; set; }

        public Task TriggerAsync(PullRequestEvent pullRequest, CancellationToken ct = default)
        {
            if (Fail)
            {
                throw new InvalidOperationException("queue unavailable");
            }

            Events.Add(pullRequest);
            return Task.CompletedTask;
        }
    }
}
