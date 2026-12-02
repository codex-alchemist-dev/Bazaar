using Bazaar.Server.Tests.Vault.Data;
using Bazaar.Server.Tests.Vault.Git;
using Bazaar.Server.Vault.Git;
using Bazaar.Server.Vault.Index;
using Bazaar.Server.Vault.Links;
using Bazaar.Server.Vault.Postgres;
using Bazaar.Testing.Postgres;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Tests.Vault.Index;

/// <summary>The startup catch-up brings the index to HEAD after notes were committed while the server was down (doc 18, "Indexing").</summary>
public sealed class VaultIndexStartupCatchUpTests(VaultDb db) : IClassFixture<VaultDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Doc(string id, string title) =>
        $"---\nid: {id}\ntype: research\ntitle: {title}\n---\n# {title}\n\nSearchable words about {title}.\n";

    [Fact]
    public async Task Notes_committed_after_the_first_commit_are_indexed_on_the_next_start()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        using var repo = new TempGitRepository();
        var vault = Guid.NewGuid();
        var git = new LibGit2GitProvider();
        var state = new VaultStateRepository(db.DataSource);
        using var indexer = new VaultIndexer(
            git,
            new VaultIndexRepository(db.DataSource),
            state,
            new VaultCommitRepository(db.DataSource),
            VaultAmbiguousLinkPolicy.Warn);
        var catchUp = new VaultIndexerCatchUp(indexer);

        // First start: the index sits at the empty first commit.
        await new VaultIndexStartupCatchUp(catchUp, git, vault, repo.Checkout).StartAsync(Ct);
        Assert.Equal(TempGitRepository.HeadOf(repo.Checkout), await state.GetIndexedCommitAsync(vault, Ct));

        // Two notes land outside the writer (no observer runs), then the server restarts.
        TempGitRepository.WriteFile(repo.Checkout, "notes/one.md", Doc("01JABCDEFGHJKMNPQRSTVWXYZ1", "One"));
        TempGitRepository.WriteFile(repo.Checkout, "notes/two.md", Doc("01JABCDEFGHJKMNPQRSTVWXYZ2", "Two"));
        var head = TempGitRepository.CommitAll(repo.Checkout, "two notes");
        await new VaultIndexStartupCatchUp(catchUp, git, vault, repo.Checkout).StartAsync(Ct);

        Assert.Equal(head, await state.GetIndexedCommitAsync(vault, Ct));
        var store = new VaultIndexRepository(db.DataSource);
        Assert.NotNull(await store.GetDocumentByPathAsync(vault, "notes/one.md", Ct));
        Assert.NotNull(await store.GetDocumentByPathAsync(vault, "notes/two.md", Ct));
    }

    [Fact]
    public async Task Notes_without_valid_front_matter_are_skipped_and_the_log_names_each_file_and_reason()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        using var repo = new TempGitRepository();
        var vault = Guid.NewGuid();
        var git = new LibGit2GitProvider();
        var log = new CapturingLogger();
        using var indexer = new VaultIndexer(
            git,
            new VaultIndexRepository(db.DataSource),
            new VaultStateRepository(db.DataSource),
            new VaultCommitRepository(db.DataSource),
            VaultAmbiguousLinkPolicy.Warn,
            log);

        TempGitRepository.WriteFile(repo.Checkout, "notes/plain.md", "# Plain\n\nNo front matter here.\n");
        TempGitRepository.WriteFile(repo.Checkout, "notes/guid-id.md", $"---\nid: {Guid.NewGuid()}\ntype: research\ntitle: Guid\n---\nBody.\n");
        TempGitRepository.WriteFile(repo.Checkout, "notes/good.md", Doc("01JABCDEFGHJKMNPQRSTVWXYZ3", "Good"));
        TempGitRepository.CommitAll(repo.Checkout, "mixed notes");

        var result = await new VaultIndexerCatchUp(indexer).CatchUpAsync(vault, repo.Checkout, "HEAD", Ct);

        Assert.Equal(["notes/guid-id.md"], result.InvalidPaths);
        Assert.NotNull(await new VaultIndexRepository(db.DataSource).GetDocumentByPathAsync(vault, "notes/good.md", Ct));
        Assert.Contains(log.Messages, m => m.Contains("notes/plain.md", StringComparison.Ordinal) && m.Contains("no front matter", StringComparison.Ordinal));
        Assert.Contains(log.Messages, m => m.Contains("notes/guid-id.md", StringComparison.Ordinal) && m.Contains("ULID", StringComparison.Ordinal));
        Assert.DoesNotContain(log.Messages, m => m.Contains("notes/good.md", StringComparison.Ordinal));
    }

    private sealed class CapturingLogger : ILogger<VaultIndexer>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add($"{logLevel}: {formatter(state, exception)}");
    }
}
