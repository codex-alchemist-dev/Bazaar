using Bazaar.RyuseiFuda.Orrery;
using Bazaar.Server.Git;
using Bazaar.Server.Projects;
using Bazaar.Server.Vault.Events;
using Bazaar.Server.Vault.Writes;

namespace Bazaar.Server.Vault.Tests.Events;

/// <summary>A landed Vault commit tells RyuseiFuda which project documents changed (doc 38, vault.changed).</summary>
public sealed class VaultChangeRyuseiObserverTests
{
    private static readonly Guid _alpha = Guid.Parse("11111111-0000-4000-8000-000000000001");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_changed_project_document_is_published_with_its_project_and_path()
    {
        var h = new Harness(new DiffEntry("projects/alpha/Plan.md", null, DiffChangeKind.Modified));

        await h.Observer.OnCommitAsync("old", "new", Ct);

        var evt = Assert.Single(h.Sink.Events);
        Assert.Equal((RyuseiExternalEventKinds.VaultChanged, _alpha, "projects/alpha/Plan.md"), (evt.Kind, evt.ProjectId, evt.VaultPath));
        Assert.Equal(1, h.Inner.Calls);
    }

    [Fact]
    public async Task Paths_outside_a_project_and_unknown_projects_publish_nothing()
    {
        var h = new Harness(
            new DiffEntry("company/constitution.md", null, DiffChangeKind.Added),
            new DiffEntry("projects/ghost/Plan.md", null, DiffChangeKind.Added),
            new DiffEntry("projects/Plan.md", null, DiffChangeKind.Added));

        await h.Observer.OnCommitAsync("old", "new", Ct);

        Assert.Empty(h.Sink.Events);
    }

    [Fact]
    public async Task One_document_is_published_once_and_the_project_is_looked_up_once_per_commit()
    {
        var h = new Harness(
            new DiffEntry("projects/alpha/a.md", null, DiffChangeKind.Added),
            new DiffEntry("projects/alpha/b.md", null, DiffChangeKind.Added),
            new DiffEntry("projects/alpha/a.md", null, DiffChangeKind.Added));

        await h.Observer.OnCommitAsync("old", "new", Ct);

        Assert.Equal(["projects/alpha/a.md", "projects/alpha/b.md"], h.Sink.Events.Select(e => e.VaultPath));
        Assert.Equal(1, h.Projects.Lookups);
    }

    [Fact]
    public async Task A_commit_that_changes_more_than_the_cap_publishes_only_the_cap()
    {
        var entries = Enumerable.Range(0, 5).Select(i => new DiffEntry($"projects/alpha/{i}.md", null, DiffChangeKind.Added)).ToArray();
        var h = new Harness(entries) { MaxEvents = 2 };

        await h.Observer.OnCommitAsync("old", "new", Ct);

        Assert.Equal(2, h.Sink.Events.Count);
    }

    [Fact]
    public async Task A_failing_sink_or_diff_never_fails_the_commit_and_the_index_observer_still_ran()
    {
        var h = new Harness(new DiffEntry("projects/alpha/a.md", null, DiffChangeKind.Added)) { SinkFails = true };
        await h.Observer.OnCommitAsync("old", "new", Ct);
        Assert.Equal(1, h.Inner.Calls);

        var broken = new Harness() { DiffFails = true };
        await broken.Observer.OnCommitAsync("old", "new", Ct);
        Assert.Equal(1, broken.Inner.Calls);
    }

    [Fact]
    public async Task A_failing_index_observer_propagates_and_publishes_nothing()
    {
        var h = new Harness(new DiffEntry("projects/alpha/a.md", null, DiffChangeKind.Added)) { InnerFails = true };

        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Observer.OnCommitAsync("old", "new", Ct));

        Assert.Empty(h.Sink.Events);
    }

    [Fact]
    public async Task Without_a_project_store_the_index_observer_still_runs_and_nothing_is_published()
    {
        var h = new Harness(new DiffEntry("projects/alpha/a.md", null, DiffChangeKind.Added)) { NoProjects = true };

        await h.Observer.OnCommitAsync("old", "new", Ct);

        Assert.Equal(1, h.Inner.Calls);
        Assert.Empty(h.Sink.Events);
    }

    [Fact]
    public async Task A_sink_that_cannot_be_resolved_yet_is_a_failed_notice_not_a_failed_commit()
    {
        var inner = new CountingObserver();
        var observer = new VaultChangeRyuseiObserver(
            inner,
            (_, _, _) => Task.FromResult<IReadOnlyList<DiffEntry>>([new DiffEntry("projects/alpha/a.md", null, DiffChangeKind.Added)]),
            () => throw new InvalidOperationException("database is not up"),
            () => new FakeProjects());

        await observer.OnCommitAsync("old", "new", Ct);

        Assert.Equal(1, inner.Calls);
    }

    [Theory]
    [InlineData("projects/alpha/Plan.md", "alpha")]
    [InlineData("projects/alpha/deep-dives/x.md", "alpha")]
    [InlineData("projects/alpha", null)]
    [InlineData("company/projects/alpha/x.md", null)]
    public void The_slug_is_the_segment_after_projects(string path, string? slug) =>
        Assert.Equal(slug, VaultChangeRyuseiObserver.SlugOf(path));

    private sealed class Harness(params DiffEntry[] diff)
    {
        public int MaxEvents { get; init; } = VaultChangeRyuseiObserver.DefaultMaxEventsPerCommit;

        public bool SinkFails { get; init; }

        public bool DiffFails { get; init; }

        public bool InnerFails { get; init; }

        public bool NoProjects { get; init; }

        public CountingObserver Inner { get; } = new();

        public RecordingSink Sink { get; } = new();

        public FakeProjects Projects { get; } = new();

        public VaultChangeRyuseiObserver Observer
        {
            get
            {
                Inner.Fail = InnerFails;
                Sink.Fail = SinkFails;
                return new VaultChangeRyuseiObserver(
                    Inner,
                    (_, _, _) => DiffFails ? throw new InvalidOperationException("diff") : Task.FromResult<IReadOnlyList<DiffEntry>>(diff),
                    () => Sink,
                    () => NoProjects ? null : Projects,
                    MaxEvents);
            }
        }
    }

    private sealed class CountingObserver : IVaultCommitObserver
    {
        public int Calls { get; private set; }

        public bool Fail { get; set; }

        public Task OnCommitAsync(string oldCommit, string newCommit, CancellationToken ct)
        {
            Calls++;
            return Fail ? throw new InvalidOperationException("index") : Task.CompletedTask;
        }
    }

    private sealed class RecordingSink : IRyuseiExternalEventSink
    {
        public List<RyuseiExternalEvent> Events { get; } = [];

        public bool Fail { get; set; }

        public Task<int> PublishAsync(RyuseiExternalEvent evt, CancellationToken ct)
        {
            if (Fail)
            {
                throw new InvalidOperationException("sink");
            }

            Events.Add(evt);
            return Task.FromResult(1);
        }
    }

    private sealed class FakeProjects : IProjectStore
    {
        public int Lookups { get; private set; }

        public Task<ProjectRecord?> GetAsync(string slug, CancellationToken ct = default)
        {
            Lookups++;
            return Task.FromResult<ProjectRecord?>(slug == "alpha"
                ? new ProjectRecord(_alpha, "alpha", "Alpha", default, "owner", DateTimeOffset.UnixEpoch, 1)
                : null);
        }

        public Task<ProjectRecord?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ProjectWriteResult> CreateAsync(ProjectActor actor, string slug, string title, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ProjectWriteResult> AddMemberAsync(ProjectActor actor, string slug, ProjectPrincipalKind kind, Guid principalId, ProjectRole role, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ProjectWriteResult> EndMembershipAsync(ProjectActor actor, string slug, ProjectPrincipalKind kind, Guid principalId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ProjectWriteResult> ArchiveAsync(ProjectActor actor, string slug, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ProjectMemberRecord>> ListMembersAsync(string slug, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
