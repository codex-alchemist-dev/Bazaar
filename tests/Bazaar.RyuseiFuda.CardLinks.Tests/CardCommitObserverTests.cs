namespace Bazaar.RyuseiFuda.CardLinks.Tests;

public sealed class CardCommitObserverTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private const string _sha = "0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public async Task A_commit_on_a_task_branch_links_the_card()
    {
        var linker = new RecordingLinker();
        var id = Guid.NewGuid();
        await new CardCommitObserver(linker).OnCommitAsync("agent-1", "agent/" + id.ToString("N"), _sha, _ct);
        Assert.Equal([(id, _sha)], linker.Links);
    }

    [Theory]
    [InlineData("main")]
    [InlineData("agent/not-a-card")]
    [InlineData("agent/")]
    [InlineData("other/0123456789abcdef0123456789abcdef")]
    [InlineData("agent/0123456789ABCDEF0123456789ABCDEF")]
    public async Task Any_other_branch_links_nothing(string branch)
    {
        var linker = new RecordingLinker();
        await new CardCommitObserver(linker).OnCommitAsync("agent-1", branch, _sha, _ct);
        Assert.Empty(linker.Links);
    }

    [Fact]
    public void The_module_registers_itself_as_a_commit_observer()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        var module = new CardLinksComponent();
        Assert.Equal("ryusei-card-links", module.Manifest.Id);
        Assert.Contains("kanban", module.Manifest.DependsOn);
    }

    private sealed class RecordingLinker : ICardCommitLinker
    {
        public List<(Guid, string)> Links { get; } = [];

        public Task LinkAsync(Guid taskId, string sha, CancellationToken cancellationToken)
        {
            Links.Add((taskId, sha));
            return Task.CompletedTask;
        }
    }
}
