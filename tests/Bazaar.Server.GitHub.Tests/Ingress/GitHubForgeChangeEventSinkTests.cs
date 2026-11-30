using Bazaar.Server.Git;
using Bazaar.Server.GitHub.Events;
using Bazaar.Server.GitHub.Ingress;

namespace Bazaar.Server.GitHub.Tests.Ingress;

/// <summary>Merged pull requests and finished CI runs reach the neutral forge change observers (doc 25 Digital Twin sources).</summary>
public sealed class GitHubForgeChangeEventSinkTests
{
    private const string _repo = "codex-alchemist-dev/Bazaar";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Observer(bool fail = false) : IForgeChangeObserver
    {
        public List<ForgeChange> Changes { get; } = [];

        public Task OnForgeChangeAsync(ForgeChange change, CancellationToken ct)
        {
            Changes.Add(change);
            return fail ? throw new InvalidOperationException("observer down") : Task.CompletedTask;
        }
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

    private static GitHubEventDelivery Delivery(string name, string action, bool merged = false, bool apply = true) => new(
        new GitHubEvent
        {
            Source = GitHubEventSource.Webhook,
            EventName = name,
            Action = action,
            EventId = "evt-1",
            RepoNodeId = "R_1",
            AuthorLogin = "agent-bot",
            AuthorAssociation = "MEMBER",
            UpdatedAt = DateTimeOffset.Parse("2026-11-30T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            Merged = merged,
            RepoFullName = _repo,
        },
        "github:test",
        apply,
        []);

    [Theory]
    [InlineData("pull_request", "closed", true, ForgeChangeKind.PullRequestMerged)]
    [InlineData("check_run", "completed", false, ForgeChangeKind.CiCompleted)]
    [InlineData("check_suite", "completed", false, ForgeChangeKind.CiCompleted)]
    public async Task A_merge_or_a_finished_check_is_reported_after_the_inner_sink(string name, string action, bool merged, ForgeChangeKind kind)
    {
        var inner = new Inner();
        var observer = new Observer();

        await new GitHubForgeChangeEventSink(inner, () => [observer]).DeliverAsync(Delivery(name, action, merged), Ct);

        Assert.Equal(1, inner.Delivered);
        var change = Assert.Single(observer.Changes);
        Assert.Equal(("github", _repo, kind), (change.Provider, change.RepoFullName, change.Kind));
    }

    [Theory]
    [InlineData("pull_request", "closed", false)]
    [InlineData("pull_request", "opened", false)]
    [InlineData("check_run", "created", false)]
    [InlineData("issues", "closed", false)]
    public async Task Other_events_report_nothing(string name, string action, bool merged)
    {
        var observer = new Observer();
        await new GitHubForgeChangeEventSink(new Inner(), () => [observer]).DeliverAsync(Delivery(name, action, merged), Ct);
        Assert.Empty(observer.Changes);
    }

    [Fact]
    public async Task An_older_event_reports_nothing_and_a_failing_observer_never_fails_the_delivery()
    {
        var observer = new Observer();
        await new GitHubForgeChangeEventSink(new Inner(), () => [observer]).DeliverAsync(Delivery("pull_request", "closed", true, apply: false), Ct);
        Assert.Empty(observer.Changes);

        var inner = new Inner();
        var healthy = new Observer();
        await new GitHubForgeChangeEventSink(inner, () => [new Observer(fail: true), healthy]).DeliverAsync(Delivery("pull_request", "closed", true), Ct);
        Assert.Equal(1, inner.Delivered);
        Assert.Single(healthy.Changes);
    }

    [Fact]
    public async Task A_failing_inner_sink_propagates_and_reports_nothing()
    {
        var observer = new Observer();
        var sink = new GitHubForgeChangeEventSink(new Inner { Fail = true }, () => [observer]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => sink.DeliverAsync(Delivery("pull_request", "closed", true), Ct));

        Assert.Empty(observer.Changes);
    }
}
