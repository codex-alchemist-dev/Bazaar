using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Mail.BuiltIn.Postgres.Tests;

/// <summary>
/// The mailbox store against PostgreSQL with the real mail core migration (mail/0021). The server comes from <c>BAZAAR_TEST_PG</c>,
/// or a Testcontainers container when it is unset (<see cref="PgSource"/>): these tests need Docker or that variable.
/// </summary>
public class PgMailboxStoreTests
{
    private static async Task<PgTestDatabase> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("mailbuiltin", MigrateAsync, ct);
    }

    /// <summary>
    /// Applies the mail core migration (mail/0021), read from the Mail assembly where it is embedded as a component file
    /// (Sql/components/mail), the same read the host's component migration source does.
    /// </summary>
    private static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct)
    {
        using var stream = typeof(MailComponent).Assembly.GetManifestResourceStream("Bazaar.Server.Mail.Sql.components.mail.0021_mail_core.sql")
            ?? throw new InvalidOperationException("mail/0021 is not embedded in Bazaar.Server.Mail.");
        using var reader = new StreamReader(stream);
        var source = new InMemoryMigrationSource([new MigrationFile("mail", 21, "mail_core", await reader.ReadToEndAsync(ct))]);
        await new MigrationRunner(dataSource, new BazaarMigrationOptions(16)).MigrateAsync(source, "linux", ct);
    }

    private static async Task<Guid> AddDomainAsync(NpgsqlDataSource data, string domain, string kind, string state, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await using var cmd = data.CreateCommand("INSERT INTO mail_domain (id, domain, backend_kind, state) VALUES ($1, $2, $3, $4)");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = domain });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = kind });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = state });
        await cmd.ExecuteNonQueryAsync(ct);
        return id;
    }

    private static async Task<Guid> AddMailboxAsync(NpgsqlDataSource data, Guid domainId, string local, string state, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await using var cmd = data.CreateCommand("INSERT INTO mail_mailbox (id, domain_id, local_part, state) VALUES ($1, $2, $3, $4)");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = domainId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = local });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = state });
        await cmd.ExecuteNonQueryAsync(ct);
        return id;
    }

    [Fact]
    public async Task A_deliverable_mailbox_is_found_case_insensitively_with_its_id()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var domain = await AddDomainAsync(db.DataSource, "bazaar.test", "builtin_server", "active", ct);
        var alice = await AddMailboxAsync(db.DataSource, domain, "alice", "active", ct);
        var store = new PgMailboxStore(db.DataSource);

        var found = await store.FindDeliverableAsync("Bazaar.Test", "ALICE", ct);

        Assert.NotNull(found);
        Assert.Equal(alice, found.Id);
        Assert.Equal(new MailboxRef("bazaar.test", "alice"), found.Address);
    }

    [Theory]
    [InlineData("imap_smtp", "active", "active")] // a domain served by another back end is not deliverable here
    [InlineData("cloudflare", "active", "active")]
    [InlineData("builtin_server", "configured", "active")] // domain not yet active
    [InlineData("builtin_server", "paused", "active")]
    [InlineData("builtin_server", "retired", "active")]
    [InlineData("builtin_server", "active", "paused")] // mailbox not active
    [InlineData("builtin_server", "active", "closed")]
    public async Task A_mailbox_is_not_deliverable_unless_domain_and_mailbox_are_active_on_the_builtin_back_end(string kind, string domainState, string mailboxState)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var domain = await AddDomainAsync(db.DataSource, "bazaar.test", kind, domainState, ct);
        await AddMailboxAsync(db.DataSource, domain, "alice", mailboxState, ct);
        var store = new PgMailboxStore(db.DataSource);

        Assert.Null(await store.FindDeliverableAsync("bazaar.test", "alice", ct));
        // It is still a Bazaar address, so submission keeps refusing mail to it.
        Assert.True(await store.IsBazaarAddressAsync("bazaar.test", "alice", ct));
    }

    [Fact]
    public async Task Unknown_addresses_are_neither_deliverable_nor_bazaar_addresses_and_odd_input_is_just_a_miss()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var domain = await AddDomainAsync(db.DataSource, "bazaar.test", "builtin_server", "active", ct);
        await AddMailboxAsync(db.DataSource, domain, "alice", "active", ct);
        var store = new PgMailboxStore(db.DataSource);

        Assert.Null(await store.FindDeliverableAsync("bazaar.test", "nobody", ct));
        Assert.Null(await store.FindDeliverableAsync("other.example", "alice", ct));
        Assert.Null(await store.FindDeliverableAsync("bazaar.test", "alice'; DROP TABLE mail_mailbox; --", ct));
        Assert.False(await store.IsBazaarAddressAsync("other.example", "alice", ct));
        Assert.False(await store.IsBazaarAddressAsync("bazaar.test", "%", ct));
        Assert.NotNull(await store.FindDeliverableAsync("bazaar.test", "alice", ct));
    }

    [Fact]
    public async Task The_same_local_part_on_two_domains_resolves_to_its_own_mailbox()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var one = await AddDomainAsync(db.DataSource, "one.test", "builtin_server", "active", ct);
        var two = await AddDomainAsync(db.DataSource, "two.test", "builtin_server", "active", ct);
        var a = await AddMailboxAsync(db.DataSource, one, "team", "active", ct);
        var b = await AddMailboxAsync(db.DataSource, two, "team", "active", ct);
        var store = new PgMailboxStore(db.DataSource);

        Assert.Equal(a, (await store.FindDeliverableAsync("one.test", "team", ct))!.Id);
        Assert.Equal(b, (await store.FindDeliverableAsync("two.test", "team", ct))!.Id);
    }

    [Fact]
    public async Task Without_a_data_source_the_composed_store_accepts_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddBazaarMailBuiltInPostgres();
        await using var provider = services.BuildServiceProvider();
        var store = provider.GetRequiredService<IMailboxStore>();

        Assert.Null(await store.FindDeliverableAsync("bazaar.test", "alice", ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.IsBazaarAddressAsync("bazaar.test", "alice", ct));
    }

    [Fact]
    public void The_component_manifest_is_a_provider()
    {
        var manifest = new MailBuiltInPostgresComponent().Manifest;

        Assert.Equal("mail-builtin-postgres", manifest.Id);
        Assert.Equal(Cdax.Core.ComponentKind.Provider, manifest.Kind);
    }
}
