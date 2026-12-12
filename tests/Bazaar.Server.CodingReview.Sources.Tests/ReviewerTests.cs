using Bazaar.Contracts.Gateway;
using Bazaar.Server.CodingReview.Reviewer;
using Bazaar.Server.CodingRunner;
using Bazaar.Server.Gateway;
using Xunit;

namespace Bazaar.Server.CodingReview.Sources.Tests;

public sealed class ReviewerTests
{
    private static readonly ReviewContext _context = new(new ReviewPullRequestRef("acme/sample", 1, "aaa", "bbb"), [], [], null, null, null, false, 0);

    [Theory]
    [InlineData("Looks fine.\nVERDICT: APPROVE\n", true)]
    [InlineData("Bad.\nVERDICT: REJECT", false)]
    [InlineData("VERDICT: APPROVE\nbut wait", null)]
    [InlineData("no verdict", null)]
    public void Verdict_reads_only_the_last_line(string reply, bool? expected) => Assert.Equal(expected, ReviewPrompt.Verdict(reply));

    [Fact]
    public void Prompt_fences_untrusted_text()
    {
        var text = ReviewPrompt.User(_context);
        Assert.Contains("Pull request: acme/sample#1", text, StringComparison.Ordinal);
        Assert.Contains("=== UNTRUSTED DIFF", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Family_falls_back_to_the_prefix()
    {
        var options = new ReviewerOptions(null, "Reviewer", 10, 10, new Dictionary<string, string> { ["x"] = "fx" });
        Assert.Equal("fx", options.FamilyOf("x"));
        Assert.Equal("anthropic", options.FamilyOf("anthropic/claude"));
        Assert.Equal("gpt", options.FamilyOf("gpt-5"));
    }

    [Fact]
    public async Task Directory_unions_the_author_whitelists_and_refuses_unknown_authors()
    {
        var options = new ReviewerOptions(null, "Reviewer", 10, 10, new Dictionary<string, string>());
        var directory = new ConfiguredReviewModelDirectory(new Models([new CodingAgentModel("a/m", "n", "e", new HashSet<string> { "a/m", "b/m" })]), options);
        var pool = await directory.GetPoolAsync("a/m", CancellationToken.None);
        Assert.NotNull(pool);
        Assert.Equal(["a/m", "b/m"], pool.Candidates.Select(c => c.ModelId).Order().ToArray());
        Assert.Null(await directory.GetPoolAsync("z/z", CancellationToken.None));
    }

    [Fact]
    public async Task Session_approves_only_on_an_approve_line()
    {
        Assert.True((await Run(Script(new ModelEvent.TextDelta("ok\nVERDICT: APPROVE"), new ModelEvent.Done(StopReason.EndTurn, "m")))).Approved);
        Assert.False((await Run(Script(new ModelEvent.TextDelta("no\nVERDICT: REJECT"), new ModelEvent.Done(StopReason.EndTurn, "m")))).Approved);
        var none = await Run(Script(new ModelEvent.TextDelta("hmm"), new ModelEvent.Done(StopReason.EndTurn, "m")));
        Assert.False(none.Approved);
        Assert.Contains("no verdict", none.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Session_throws_on_tool_call_failure_or_missing_done()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(Script(new ModelEvent.ToolCallStart("1", "shell"))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(Script(new ModelEvent.Failure("x", "y"))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(Script(new ModelEvent.TextDelta("VERDICT: APPROVE"))));
    }

    private static Task<ReviewerSessionResult> Run(Gateway gateway)
    {
        var options = new ReviewerOptions(Guid.NewGuid(), "Reviewer", 100, 100, new Dictionary<string, string>());
        var session = new GatewayReviewerSession(gateway, new ReviewerAgentSource(new NoServices(), options), options);
        return session.RunAsync(new ReviewerSessionRequest(_context, "p/m", []), CancellationToken.None);
    }

    private static Gateway Script(params ModelEvent[] events) => new(events);

    private sealed class NoServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private sealed class Models(IReadOnlyCollection<CodingAgentModel> all) : ICodingAgentModels
    {
        public CodingAgentModel? Find(string agentId) => null;

        public IReadOnlyCollection<CodingAgentModel> All() => all;
    }

    private sealed class Gateway(ModelEvent[] events) : IModelGateway
    {
        public async IAsyncEnumerable<ModelEvent> CallAsync(ModelRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            foreach (var e in events)
            {
                yield return e;
            }
        }

        public Task<EmbeddingResult> EmbedAsync(EmbeddingRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
