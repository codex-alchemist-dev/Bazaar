namespace Bazaar.RyuseiFuda.CardLinks.Tests;

public sealed class CardDraftPrObserverTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_draft_pr_from_a_task_branch_links_the_card()
    {
        var linker = new RecordingLinker();
        var id = Guid.NewGuid();
        await new CardDraftPrObserver(linker).OnDraftPrAsync("agent-1", "agent/" + id.ToString("N"), 7, "https://ghe.example.test/acme/sample/pull/7", _ct);
        Assert.Equal([(id, "acme/sample#7")], linker.Links);
    }

    [Theory]
    [InlineData("main", "https://github.com/acme/sample/pull/7")]
    [InlineData("agent/not-a-card", "https://github.com/acme/sample/pull/7")]
    [InlineData("agent/0123456789abcdef0123456789abcdef", "https://github.com/acme/sample/issues/7")]
    [InlineData("agent/0123456789abcdef0123456789abcdef", "https://github.com/acme/sample/pull/8")]
    [InlineData("agent/0123456789abcdef0123456789abcdef", "not a url")]
    [InlineData("agent/0123456789abcdef0123456789abcdef", "https://github.com/pull/7")]
    public async Task Anything_else_links_nothing(string branch, string url)
    {
        var linker = new RecordingLinker();
        await new CardDraftPrObserver(linker).OnDraftPrAsync("agent-1", branch, 7, url, _ct);
        Assert.Empty(linker.Links);
    }

    private sealed class RecordingLinker : ICardPrLinker
    {
        public List<(Guid, string)> Links { get; } = [];

        public Task LinkAsync(Guid taskId, string prRef, CancellationToken cancellationToken)
        {
            Links.Add((taskId, prRef));
            return Task.CompletedTask;
        }
    }
}
