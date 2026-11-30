using Bazaar.Server.Org;
using Bazaar.Server.Org.Data;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Org.Tests;

/// <summary>
/// <see cref="IOrgRelationStore.ReplaceAsync"/> on real PostgreSQL (doc 24 section 2): the end and the insert are one transaction,
/// and a refused replace leaves the old edge live.
/// </summary>
public sealed class OrgRelationReplaceTests(OrgDb db) : IClassFixture<OrgDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset _start = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _later = _start.AddDays(2);

    private OrgRelationRepository Repo => new(db.DataSource);

    private static NewOrgRelation ReportsTo(Guid from, Guid to, Guid? project, DateTimeOffset at) =>
        new(Guid.CreateVersion7(), OrgRelationKind.ReportsTo, from, to, project, at, Guid.CreateVersion7());

    [Fact]
    public async Task Replace_ends_the_live_edge_and_inserts_the_new_one_with_a_version_bump()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var (a, b, c) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var old = await Repo.InsertAsync(ReportsTo(a, b, null, _start), null, Ct);

        var stored = await Repo.ReplaceAsync(old.Id, old.Version, ReportsTo(a, c, null, _later), _later, Ct);

        Assert.NotNull(stored);
        Assert.Equal(c, stored.ToAgentId);
        Assert.Equal(1, stored.Version);
        var live = (await Repo.ListByScopeAsync(null, includeEnded: true, ct: Ct)).Single(r => r.Id == old.Id);
        Assert.Equal(_later, live.EndsAt);
        Assert.Equal(old.Version + 1, live.Version);
        var liveEdges = (await Repo.ListByScopeAsync(null, ct: Ct)).Where(r => r.FromAgentId == a).ToList();
        Assert.Equal([stored.Id], liveEdges.Select(r => r.Id));
    }

    [Fact]
    public async Task Replace_with_a_stale_version_writes_nothing()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var (a, b, c) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var old = await Repo.InsertAsync(ReportsTo(a, b, null, _start), null, Ct);

        var stored = await Repo.ReplaceAsync(old.Id, old.Version + 5, ReportsTo(a, c, null, _later), _later, Ct);

        Assert.Null(stored);
        var edges = (await Repo.ListByScopeAsync(null, includeEnded: true, ct: Ct)).Where(r => r.FromAgentId == a).ToList();
        var only = Assert.Single(edges);
        Assert.Equal(b, only.ToAgentId);
        Assert.Null(only.EndsAt);
    }

    [Fact]
    public async Task Replace_that_would_close_a_cycle_throws_and_keeps_the_old_edge_live()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var (a, b) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await Repo.InsertAsync(ReportsTo(b, a, null, _start), null, Ct);
        var old = await Repo.InsertAsync(ReportsTo(a, Guid.CreateVersion7(), null, _start), null, Ct);

        // a reports to b (which reports to a): replacing a's edge with b closes a loop, so the whole replace is refused.
        await Assert.ThrowsAsync<OrgCycleException>(() => Repo.ReplaceAsync(old.Id, old.Version, ReportsTo(a, b, null, _later), _later, Ct));

        var stillLive = (await Repo.ListByScopeAsync(null, ct: Ct)).Single(r => r.Id == old.Id);
        Assert.Equal(old.Version, stillLive.Version);
        Assert.Null(stillLive.EndsAt);
    }

    [Fact]
    public async Task Replace_without_an_edge_to_end_only_inserts()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var (a, b) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        var stored = await Repo.ReplaceAsync(null, 0, ReportsTo(a, b, Guid.CreateVersion7(), _start), _start, Ct);

        Assert.NotNull(stored);
        Assert.Null(stored.EndsAt);
    }
}
