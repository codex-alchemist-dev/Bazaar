using Bazaar.Server.Twin.Postgres;
using Bazaar.Server.Twin.Prose;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Twin.Postgres.Tests;

/// <summary>The Postgres Digital Twin fact store against a real PostgreSQL.</summary>
public sealed class PgTwinFactStoreTests(TwinDb db) : IClassFixture<TwinDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset _extracted = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _observed = new(2026, 11, 29, 17, 30, 0, TimeSpan.Zero);

    private async Task<PgTwinFactStore> FreshAsync()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await db.ClearAsync();
        return new PgTwinFactStore(db.DataSource);
    }

    private static TwinFactEntry Fact(
        string project,
        string kind,
        string subject,
        string value = "1.0.0",
        TwinFactState state = TwinFactState.Active,
        IReadOnlyList<TwinSourceRef>? refs = null,
        DateTimeOffset? observed = null) =>
        new(project, kind, subject, value, 0.75, state, TwinTrust.AgentVerified, "repo-file",
            refs ?? [new TwinSourceRef("repo-file", $"src/{subject}.csproj")], observed, _extracted);

    [Fact]
    public async Task Upsert_then_list_round_trips_every_field_including_source_refs()
    {
        var store = await FreshAsync();
        var withCommit = Fact(
            "alpha",
            "dependency",
            "npgsql",
            value: "10.0.3",
            refs:
            [
                new TwinSourceRef("repo-file", "Directory.Packages.props", "a1b2c3d"),
                new TwinSourceRef("lock-file", "packages.lock.json"),
            ],
            observed: _observed);
        var noSourceCommit = Fact("alpha", "pr-state", "review-7", value: "open");
        await store.UpsertAsync([withCommit, noSourceCommit], Ct);

        var listed = await store.ListAsync("alpha", Ct);

        Assert.Equal(2, listed.Count);
        var dependency = listed[0];
        Assert.Equal("alpha", dependency.ProjectId);
        Assert.Equal("dependency", dependency.Kind);
        Assert.Equal("npgsql", dependency.Subject);
        Assert.Equal("10.0.3", dependency.Value);
        Assert.Equal(0.75, dependency.Confidence);
        Assert.Equal(TwinFactState.Active, dependency.State);
        Assert.Equal(TwinTrust.AgentVerified, dependency.Trust);
        Assert.Equal("repo-file", dependency.OriginKind);
        Assert.Equal(withCommit.SourceRefs, dependency.SourceRefs);
        Assert.Equal(withCommit.FactId, dependency.FactId);
        Assert.Equal(_observed, dependency.ObservedAt);
        Assert.Equal(_extracted, dependency.ExtractedAt);

        var pr = listed[1];
        Assert.Equal("pr-state", pr.Kind);
        Assert.Equal("review-7", pr.Subject);
        Assert.Equal("open", pr.Value);
        Assert.Null(pr.ObservedAt);
        Assert.Equal(noSourceCommit.SourceRefs, pr.SourceRefs);
        Assert.Null(pr.SourceRefs[0].Commit);
    }

    [Fact]
    public async Task A_second_upsert_of_the_same_identity_replaces_the_first()
    {
        var store = await FreshAsync();
        await store.UpsertAsync([Fact("alpha", "dependency", "npgsql", value: "9.0.0")], Ct);
        await store.UpsertAsync([Fact("alpha", "dependency", "npgsql", value: "10.0.3", state: TwinFactState.Stale)], Ct);

        var listed = await store.ListAsync("alpha", Ct);

        var fact = Assert.Single(listed);
        Assert.Equal("10.0.3", fact.Value);
        Assert.Equal(TwinFactState.Stale, fact.State);
        Assert.Equal(Fact("alpha", "dependency", "npgsql").FactId, fact.FactId);
    }

    [Fact]
    public async Task Replace_supersedes_facts_no_longer_produced_and_leaves_other_projects_alone()
    {
        var store = await FreshAsync();
        await store.UpsertAsync(
        [
            Fact("alpha", "dependency", "npgsql"),
            Fact("alpha", "dependency", "xunit"),
            Fact("alpha", "pr-state", "review-7"),
            Fact("beta", "dependency", "npgsql"),
        ], Ct);

        await store.ReplaceProjectAsync("alpha", [Fact("alpha", "dependency", "npgsql", value: "10.0.3")], Ct);

        var alpha = await store.ListAsync("alpha", Ct);
        Assert.Equal(["npgsql", "xunit", "review-7"], alpha.Select(f => f.Subject));
        Assert.Equal(TwinFactState.Active, alpha[0].State);
        Assert.Equal("10.0.3", alpha[0].Value);
        Assert.Equal(TwinFactState.Superseded, alpha[1].State);
        Assert.Equal(TwinFactState.Superseded, alpha[2].State);

        var beta = Assert.Single(await store.ListAsync("beta", Ct));
        Assert.Equal(TwinFactState.Active, beta.State);

        // A fact the rebuild produces again comes back as active.
        await store.ReplaceProjectAsync("alpha", [Fact("alpha", "dependency", "xunit")], Ct);
        Assert.Equal(TwinFactState.Active, (await store.ListAsync("alpha", Ct))[1].State);
    }

    [Fact]
    public async Task Replace_with_a_fact_from_another_project_throws_and_writes_nothing()
    {
        var store = await FreshAsync();
        await store.UpsertAsync([Fact("alpha", "dependency", "npgsql")], Ct);

        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            store.ReplaceProjectAsync("alpha", [Fact("alpha", "dependency", "xunit"), Fact("beta", "dependency", "npgsql")], Ct));

        Assert.Contains("beta", error.Message, StringComparison.Ordinal);
        var alpha = await store.ListAsync("alpha", Ct);
        Assert.Equal(["npgsql"], alpha.Select(f => f.Subject));
        Assert.Equal(TwinFactState.Active, alpha[0].State);
    }

    [Fact]
    public async Task Mark_stale_touches_only_active_facts_of_that_project()
    {
        var store = await FreshAsync();
        await store.UpsertAsync([Fact("alpha", "dependency", "npgsql"), Fact("alpha", "dependency", "xunit")], Ct);
        await store.ReplaceProjectAsync("alpha", [Fact("alpha", "dependency", "npgsql")], Ct);
        await store.UpsertAsync([Fact("beta", "dependency", "npgsql")], Ct);

        await store.MarkProjectStaleAsync("alpha", Ct);

        var alpha = await store.ListAsync("alpha", Ct);
        Assert.Equal(TwinFactState.Stale, alpha[0].State);
        Assert.Equal(TwinFactState.Superseded, alpha[1].State);
        Assert.Equal(TwinFactState.Active, Assert.Single(await store.ListAsync("beta", Ct)).State);
    }

    [Fact]
    public async Task Projects_are_listed_in_ordinal_order()
    {
        var store = await FreshAsync();
        await store.UpsertAsync(
        [
            Fact("zeta", "dependency", "npgsql"),
            Fact("alpha", "dependency", "npgsql"),
            Fact("Beta", "dependency", "npgsql"),
            Fact("alpha", "pr-state", "review-7"),
        ], Ct);

        Assert.Equal(["Beta", "alpha", "zeta"], await store.ListProjectsAsync(Ct));
        Assert.Empty(await store.ListAsync("unknown", Ct));
    }

    [Fact]
    public async Task Blank_identity_throws_before_touching_the_database()
    {
        var store = await FreshAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => store.UpsertAsync([Fact("alpha", "dependency", " ")], Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => store.UpsertAsync([Fact("alpha", "", "npgsql")], Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => store.UpsertAsync([Fact("", "dependency", "npgsql")], Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => store.ReplaceProjectAsync("alpha", [Fact("alpha", "dependency", "\t")], Ct));

        Assert.Empty(await store.ListProjectsAsync(Ct));
    }
}
