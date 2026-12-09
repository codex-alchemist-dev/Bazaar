using Bazaar.Server.Git;
using Bazaar.Server.OutcomeLedger;
using Bazaar.Server.OutcomeLedger.Abstractions;
using Bazaar.Server.OutcomeLedger.GitHub;

namespace Bazaar.Server.OutcomeLedger.GitHub.Tests;

/// <summary>PR facts become ledger evidence (doc 21 merged-PR and revert facts; doc 11).</summary>
public sealed class ForgeOutcomeObserverTests
{
    private const string _repo = "org/r";
    private static readonly DateTimeOffset _merged = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly Guid _agent = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Lookup(params (int Number, string? Author)[] known) : IForgeMergedPrLookup
    {
        public Task<ForgeMergedPr?> FindMergedAsync(string provider, string repoFullName, int number, CancellationToken ct) =>
            Task.FromResult(provider == "github" && repoFullName == _repo ? known.Where(k => k.Number == number).Select(k => new ForgeMergedPr(_merged, k.Author)).FirstOrDefault() : null);
    }

    private sealed class Agents(params string[] logins) : IForgeAgentDirectory
    {
        public Task<Guid?> ResolveAgentAsync(string provider, string login, CancellationToken ct) =>
            Task.FromResult<Guid?>(provider == "github" && logins.Contains(login) ? _agent : null);
    }

    private static (OutcomeLedgerForgePrFactObserver Observer, InMemoryOutcomeLedgerStore Store) Build(string tag = "unclassified", params (int, string?)[] known)
    {
        var store = new InMemoryOutcomeLedgerStore();
        var recorder = new OutcomeRecorder(store, new OutcomeWeights(), TimeProvider.System, []);
        var resolver = new ForgePrAttributionResolver(new Lookup(known), new Agents("agent-bot"), new GitHubOutcomeAttributionOptions { DefaultTag = tag });
        return (new OutcomeLedgerForgePrFactObserver(new GitHubOutcomeIngest(recorder, resolver, new GitHubOutcomeOptions())), store);
    }

    [Fact]
    public async Task A_merge_is_not_evidence()
    {
        var (observer, store) = Build(known: (5, "agent-bot"));

        await observer.OnPrFactAsync(new PrMerged("github", _repo, 5, _merged, "Add", "agent-bot", _merged), Ct);

        Assert.Empty(store.Rows);
    }

    [Fact]
    public async Task A_revert_inside_the_window_is_recorded_for_the_author_agent_with_the_revert_dedupe_key()
    {
        var (observer, store) = Build("csharp", (5, "agent-bot"));
        var fact = new PrReverted("github", _repo, 5, _merged.AddDays(3), 9, _merged);

        await observer.OnPrFactAsync(fact, Ct);
        await observer.OnPrFactAsync(fact, Ct);

        var row = Assert.Single(store.Rows).Record;
        Assert.Equal(OutcomeKind.Revert, row.Kind);
        Assert.Equal(0m, row.X);
        Assert.Equal("org/r#5", row.PrRef);
        Assert.Equal(OutcomeDedupeKey.For("github", "revert:org/r#5:org/r#9"), row.DedupeKey);
        var who = Assert.Single(row.Attributions);
        Assert.Equal((_agent.ToString("D"), "author", "csharp"), (who.AgentId, who.Role, who.Tag));
    }

    [Fact]
    public async Task A_revert_outside_the_window_is_not_evidence()
    {
        var (observer, store) = Build(known: (5, "agent-bot"));

        await observer.OnPrFactAsync(new PrReverted("github", _repo, 5, _merged.AddDays(15), 9, _merged), Ct);

        Assert.Empty(store.Rows);
    }

    [Fact]
    public async Task A_revert_of_a_PR_by_a_non_agent_records_nothing()
    {
        var (observer, store) = Build(known: (5, "some-human"));

        await observer.OnPrFactAsync(new PrReverted("github", _repo, 5, _merged.AddDays(1), 9, _merged), Ct);

        Assert.Empty(store.Rows);
    }

    [Fact]
    public async Task A_fact_from_another_provider_is_ignored()
    {
        var (observer, store) = Build(known: (5, "agent-bot"));

        await observer.OnPrFactAsync(new PrReverted("gitlab", _repo, 5, _merged.AddDays(1), 9, _merged), Ct);

        Assert.Empty(store.Rows);
    }

    [Fact]
    public async Task The_resolver_gives_the_author_agent_the_default_tag_and_nothing_for_others()
    {
        var resolver = new ForgePrAttributionResolver(new Lookup((5, "agent-bot"), (6, "some-human"), (7, null)), new Agents("agent-bot"), new GitHubOutcomeAttributionOptions());

        Assert.Equal(new OutcomeAttribution(_agent.ToString("D"), "author", "unclassified"), Assert.Single(await resolver.ResolveAsync(_repo, 5, Ct)));
        Assert.Empty(await resolver.ResolveAsync(_repo, 6, Ct));
        Assert.Empty(await resolver.ResolveAsync(_repo, 7, Ct));
        Assert.Empty(await resolver.ResolveAsync(_repo, 8, Ct));
    }
}
