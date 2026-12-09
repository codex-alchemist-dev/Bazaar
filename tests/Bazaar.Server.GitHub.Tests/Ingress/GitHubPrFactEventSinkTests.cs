using Bazaar.Server.Git;
using Bazaar.Server.GitHub.Events;
using Bazaar.Server.GitHub.Ingress;
using Bazaar.Server.GitHub.Pr;

namespace Bazaar.Server.GitHub.Tests.Ingress;

/// <summary>Merged PRs and merged reverts reach the neutral PR fact observers (doc 21, merged-PR facts).</summary>
public sealed class GitHubPrFactEventSinkTests
{
    private const string _repo = "codex-alchemist-dev/Bazaar";
    private static readonly DateTimeOffset _closed = DateTimeOffset.Parse("2026-12-09T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
    private static readonly DateTimeOffset _originalMerged = DateTimeOffset.Parse("2026-12-01T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Observer(bool fail = false) : IForgePrFactObserver
    {
        public List<ForgePrFact> Facts { get; } = [];

        public Task OnPrFactAsync(ForgePrFact fact, CancellationToken ct)
        {
            Facts.Add(fact);
            return fail ? throw new InvalidOperationException("observer down") : Task.CompletedTask;
        }
    }

    private sealed class Inner : IGitHubEventSink
    {
        public int Delivered { get; private set; }

        public Task DeliverAsync(GitHubEventDelivery delivery, CancellationToken cancellationToken)
        {
            Delivered++;
            return Task.CompletedTask;
        }
    }

    private sealed class Lookup(params (int Number, ForgeMergedPr Pr)[] known) : IGitHubMergedPrLookup
    {
        public bool Throw { get; init; }

        public Task<ForgeMergedPr?> FindMergedAsync(string repoFullName, int number, CancellationToken cancellationToken)
        {
            if (Throw)
            {
                throw new InvalidOperationException("db down");
            }

            return Task.FromResult(repoFullName == _repo ? known.Where(k => k.Number == number).Select(k => k.Pr).FirstOrDefault() : null);
        }
    }

    private static GitHubEventDelivery Delivery(string title = "Add the thing", string? body = null, bool merged = true, bool apply = true, string action = "closed", string name = "pull_request") => new(
        new GitHubEvent
        {
            Source = GitHubEventSource.Webhook,
            EventName = name,
            Action = action,
            EventId = "evt-1",
            RepoNodeId = "R_1",
            AuthorLogin = "sender",
            AuthorAssociation = "MEMBER",
            UpdatedAt = _closed,
            Merged = merged,
            Number = 50,
            Title = title,
            Body = body,
            PrAuthorLogin = "agent-bot",
            RepoFullName = _repo,
        },
        "github:test",
        apply,
        []);

    private static Lookup Knows12() => new((12, new ForgeMergedPr(_originalMerged, "agent-bot")));

    [Fact]
    public async Task A_merged_PR_gives_a_PrMerged_after_the_inner_sink()
    {
        var inner = new Inner();
        var observer = new Observer();

        await new GitHubPrFactEventSink(inner, () => [observer], new Lookup()).DeliverAsync(Delivery(), Ct);

        Assert.Equal(1, inner.Delivered);
        var fact = Assert.IsType<PrMerged>(Assert.Single(observer.Facts));
        Assert.Equal(("github", _repo, 50, "Add the thing", "agent-bot", _closed), (fact.Provider, fact.RepoFullName, fact.Number, fact.Title, fact.AuthorLogin, fact.MergedAt));
    }

    [Fact]
    public async Task A_revert_of_a_known_merged_PR_also_gives_a_PrReverted()
    {
        var observer = new Observer();

        await new GitHubPrFactEventSink(new Inner(), () => [observer], Knows12())
            .DeliverAsync(Delivery("Revert \"Add the thing\"", "Reverts codex-alchemist-dev/Bazaar#12"), Ct);

        Assert.Equal(2, observer.Facts.Count);
        Assert.IsType<PrMerged>(observer.Facts[0]);
        var reverted = Assert.IsType<PrReverted>(observer.Facts[1]);
        Assert.Equal((12, 50, _originalMerged, _closed), (reverted.Number, reverted.RevertNumber, reverted.OriginalMergedAt, reverted.OccurredAt));
    }

    [Theory]
    [InlineData("Reverts #13")]
    [InlineData("Reverts other/repo#12")]
    [InlineData("no reference")]
    public async Task A_revert_of_an_unknown_or_foreign_PR_gives_only_PrMerged(string body)
    {
        var observer = new Observer();

        await new GitHubPrFactEventSink(new Inner(), () => [observer], Knows12()).DeliverAsync(Delivery("Revert \"Add the thing\"", body), Ct);

        Assert.IsType<PrMerged>(Assert.Single(observer.Facts));
    }

    [Fact]
    public async Task A_failing_observer_or_lookup_does_not_fail_the_delivery_and_other_observers_still_run()
    {
        var good = new Observer();

        await new GitHubPrFactEventSink(new Inner(), () => [new Observer(fail: true), good], Knows12()).DeliverAsync(Delivery(), Ct);
        await new GitHubPrFactEventSink(new Inner(), () => [good], new Lookup { Throw = true }).DeliverAsync(Delivery("Revert \"x\"", "Reverts #12"), Ct);

        Assert.Single(good.Facts);
    }

    [Theory]
    [InlineData(false, true, "closed", "pull_request")]
    [InlineData(true, false, "closed", "pull_request")]
    [InlineData(true, true, "opened", "pull_request")]
    [InlineData(true, true, "closed", "issues")]
    public async Task A_delivery_that_was_not_applied_or_is_not_a_merge_emits_nothing(bool apply, bool merged, string action, string name)
    {
        var inner = new Inner();
        var observer = new Observer();

        await new GitHubPrFactEventSink(inner, () => [observer], Knows12()).DeliverAsync(Delivery(merged: merged, apply: apply, action: action, name: name), Ct);

        Assert.Equal(1, inner.Delivered);
        Assert.Empty(observer.Facts);
    }
}
