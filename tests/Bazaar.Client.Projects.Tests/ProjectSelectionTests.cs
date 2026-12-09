using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Projects;

namespace Bazaar.Client.Projects.Tests;

public class ProjectSelectionTests
{
    private static readonly Guid _alpha = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid _beta = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private const string _twoProjects = """
        {"projects":[{"id":"11111111-1111-1111-1111-111111111111","name":"Alpha"},{"id":"22222222-2222-2222-2222-222222222222","name":"Beta"}],"agents":[],"edges":[]}
        """;

    [Fact]
    public async Task The_source_sends_the_bearer_and_parses_the_projects()
    {
        var handler = new StubHandler(HttpStatusCode.OK, _twoProjects);
        var source = OrgDirectoryProjectSource.Create(new ServerEndpoint(new Uri("http://localhost:5000/"), "tok"), handler);

        var projects = await source.ListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal("/company/org", handler.Path);
        Assert.Equal("Bearer tok", handler.Authorization);
        Assert.Equal([new ClientProject(_alpha, "Alpha"), new ClientProject(_beta, "Beta")], projects);
    }

    [Fact]
    public async Task A_non_200_answer_throws_so_the_start_treats_it_as_no_project()
    {
        var source = OrgDirectoryProjectSource.Create(new ServerEndpoint(new Uri("http://localhost:5000/"), "tok"), new StubHandler(HttpStatusCode.InternalServerError, "{}"));

        await Assert.ThrowsAsync<HttpRequestException>(async () => await source.ListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_project_without_a_guid_id_is_rejected()
    {
        var source = OrgDirectoryProjectSource.Create(new ServerEndpoint(new Uri("http://localhost:5000/"), "tok"), new StubHandler(HttpStatusCode.OK, """{"projects":[{"id":"p1","name":"P"}]}"""));

        await Assert.ThrowsAsync<InvalidDataException>(async () => await source.ListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Resolve_uses_the_remembered_project_when_it_is_listed()
    {
        var selection = new ProjectSelection(new FixedSource(_alpha, _beta), new MemoryStore(_beta));

        Assert.Equal(_beta, await selection.ResolveAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Select_remembers_a_listed_project_and_refuses_an_unlisted_one()
    {
        var store = new MemoryStore(null);
        var selection = new ProjectSelection(new FixedSource(_alpha, _beta), store);

        Assert.False(await selection.SelectAsync(Guid.NewGuid(), TestContext.Current.CancellationToken));
        Assert.Null(store.Value);

        Assert.True(await selection.SelectAsync(_alpha, TestContext.Current.CancellationToken));
        Assert.Equal(_alpha, store.Value);
    }

    [Fact]
    public async Task A_failing_source_resolves_to_no_project_and_is_reported()
    {
        var reported = new List<string>();
        var selection = new ProjectSelection(new FailingSource(), new MemoryStore(null));

        var result = await selection.ResolveWithinAsync(TimeSpan.FromSeconds(3), reported.Add);

        Assert.Null(result);
        Assert.Single(reported);
    }

    [Fact]
    public async Task A_source_that_runs_past_the_budget_resolves_to_no_project()
    {
        var reported = new List<string>();
        var selection = new ProjectSelection(new SlowSource(), new MemoryStore(null));

        var result = await selection.ResolveWithinAsync(TimeSpan.FromMilliseconds(50), reported.Add);

        Assert.Null(result);
        Assert.Single(reported);
    }

    private sealed class FixedSource(params Guid[] ids) : IProjectSource
    {
        public Task<IReadOnlyList<ClientProject>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ClientProject>>(ids.Select((id, i) => new ClientProject(id, "P" + i)).ToArray());
    }

    private sealed class FailingSource : IProjectSource
    {
        public Task<IReadOnlyList<ClientProject>> ListAsync(CancellationToken cancellationToken) => throw new HttpRequestException("down");
    }

    private sealed class SlowSource : IProjectSource
    {
        public async Task<IReadOnlyList<ClientProject>> ListAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return [];
        }
    }

    private sealed class MemoryStore(Guid? initial) : IProjectSelectionStore
    {
        public Guid? Value { get; private set; } = initial;

        public Guid? Load() => Value;

        public bool Save(Guid projectId)
        {
            Value = projectId;
            return true;
        }
    }

    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }

        public string? Path { get; private set; }

        public string? Authorization { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Path = request.RequestUri?.AbsolutePath;
            Authorization = request.Headers.Authorization?.ToString();
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, new MediaTypeHeaderValue("application/json")) });
        }
    }
}
