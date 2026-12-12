using Bazaar.Server.CodingRunner;

namespace Bazaar.Server.CodingReview.Reviewer.Tests;

public sealed class ConfiguredReviewModelDirectoryTests
{
    private sealed class FakeModels(params CodingAgentModel[] agents) : ICodingAgentModels
    {
        public CodingAgentModel? Find(string agentId) => null;

        public IReadOnlyCollection<CodingAgentModel> All() => agents;
    }

    private static CodingAgentModel Agent(string model, params string[] whitelist) =>
        new(model, "Name", "name@example.invalid", new HashSet<string>(whitelist, StringComparer.Ordinal));

    private static ReviewerOptions Options() =>
        new(null, "Reviewer", 1500, 8000, new Dictionary<string, string>(StringComparer.Ordinal));

    [Fact]
    public async Task An_author_model_no_agent_uses_gives_no_pool_so_no_review_runs()
    {
        var directory = new ConfiguredReviewModelDirectory(new FakeModels(Agent("author-a", "m1")), Options());

        Assert.Null(await directory.GetPoolAsync("unknown-model", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_pool_is_the_union_of_the_whitelists_of_the_agents_on_that_author_model_only()
    {
        var models = new FakeModels(
            Agent("author-a", "m1", "m2"),
            Agent("author-a", "m2", "m3"),
            Agent("author-b", "other-only"));
        var directory = new ConfiguredReviewModelDirectory(models, Options());

        var pool = await directory.GetPoolAsync("author-a", TestContext.Current.CancellationToken);

        Assert.NotNull(pool);
        Assert.Equal("author-a", pool.AuthorModelId);
        Assert.Equal("author", pool.AuthorFamily);
        Assert.Equal(["m1", "m2", "m3"], pool.Candidates.Select(c => c.ModelId).OrderBy(id => id, StringComparer.Ordinal));
        Assert.DoesNotContain(pool.Candidates, c => c.ModelId == "other-only");
    }

    [Fact]
    public async Task Each_candidate_carries_the_family_the_options_give_it()
    {
        var options = new ReviewerOptions(null, "Reviewer", 1500, 8000, new Dictionary<string, string>(StringComparer.Ordinal) { ["m2"] = "fam-two" });
        var directory = new ConfiguredReviewModelDirectory(new FakeModels(Agent("author-a", "m1", "m2")), options);

        var pool = await directory.GetPoolAsync("author-a", TestContext.Current.CancellationToken);

        Assert.NotNull(pool);
        Assert.Equal("fam-two", pool.Candidates.Single(c => c.ModelId == "m2").Family);
        Assert.Equal("m1", pool.Candidates.Single(c => c.ModelId == "m1").Family);
    }

    [Fact]
    public async Task An_author_whose_whitelist_is_empty_gets_a_pool_with_no_candidates()
    {
        var directory = new ConfiguredReviewModelDirectory(new FakeModels(Agent("author-a")), Options());

        var pool = await directory.GetPoolAsync("author-a", TestContext.Current.CancellationToken);

        Assert.NotNull(pool);
        Assert.Empty(pool.Candidates);
    }
}
