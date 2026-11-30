using System.Reflection;
using System.Security.Cryptography;
using Bazaar.Secrets;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Identity;
using Bazaar.Server.Mail;
using Bazaar.Server.Mail.BuiltIn.Identity.Postgres;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Bazaar.Server.Mail.BuiltIn.Identity.Postgres.Tests;

/// <summary>
/// The credential store against PostgreSQL with its real migration (mail_builtin_identity/0001). The server comes from
/// <c>BAZAAR_TEST_PG</c>, or a Testcontainers container when it is unset (<see cref="PgSource"/>): the database tests need Docker or
/// that variable, and skip on a Windows host without it.
/// </summary>
public class PgMailboxCredentialStoreTests
{
    private static readonly MailboxRef _alice = new("bazaar.test", "alice");
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static string MigrationText()
    {
        var assembly = typeof(PgMailboxCredentialStore).Assembly;
        var name = Assert.Single(assembly.GetManifestResourceNames(), n => n.EndsWith(".mail_builtin_identity.0001_mail_builtin_credential.sql", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static async Task<PgTestDatabase> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("mailcred", MigrateAsync, ct);
    }

    private static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct)
    {
        var source = new InMemoryMigrationSource([new MigrationFile("mail_builtin_identity", 1, "mail_builtin_credential", MigrationText())]);
        await new MigrationRunner(dataSource, new BazaarMigrationOptions(16)).MigrateAsync(source, "linux", ct);
    }

    private static MailboxCredentialRecord Record(MailboxRef mailbox, string label = "laptop", DateTimeOffset? expires = null) =>
        new(Guid.NewGuid(), mailbox, label, RandomNumberGenerator.GetBytes(32), _now, expires, null);

    [Fact]
    public void The_migration_is_embedded_additive_and_has_no_plaintext_column()
    {
        // Comment lines say "never the secret"; only the statements count.
        var sql = string.Join('\n', MigrationText().Split('\n').Where(l => !l.TrimStart().StartsWith("--", StringComparison.Ordinal)));

        Assert.Contains("CREATE TABLE mail_builtin_credential", sql, StringComparison.Ordinal);
        Assert.Contains("octet_length(hash) = 32", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DROP ", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("REFERENCES", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void The_registration_replaces_the_default_store_in_either_call_order()
    {
        using var data = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=unused;Username=unused");
        foreach (var pgFirst in new[] { true, false })
        {
            var services = new ServiceCollection();
            services.AddSingleton(data);
            services.AddLogging();
            if (pgFirst)
            {
                services.AddBazaarMailBuiltInIdentityPostgres();
            }

            services.AddBazaarMailBuiltInIdentity();
            if (!pgFirst)
            {
                services.AddBazaarMailBuiltInIdentityPostgres();
            }

            using var provider = services.BuildServiceProvider();

            Assert.IsType<PgMailboxCredentialStore>(provider.GetRequiredService<IMailboxCredentialStore>());
        }
    }

    [Fact]
    public void Without_a_data_source_the_store_is_the_unavailable_one()
    {
        var services = new ServiceCollection();
        services.AddBazaarMailBuiltInIdentityPostgres();
        using var provider = services.BuildServiceProvider();

        Assert.IsType<UnavailableMailboxCredentialStore>(provider.GetRequiredService<IMailboxCredentialStore>());
    }

    [Fact]
    public void The_component_declares_a_postgres_provider_manifest()
    {
        var manifest = MailBuiltInIdentityPostgresComponent.ManifestDefinition;

        Assert.Equal("mail-builtin-identity-postgres", manifest.Id);
        Assert.Equal(Cdax.Core.ComponentKind.Provider, manifest.Kind);
        Assert.NotEmpty(manifest.Description!);
        Assert.NotEmpty(manifest.Tags!);
    }

    [Fact]
    public async Task A_credential_is_stored_listed_found_and_revoked()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PgMailboxCredentialStore(db.DataSource);
        var record = Record(new MailboxRef("Bazaar.Test", "ALICE"), expires: _now.AddDays(1));

        Assert.True(await store.TryAddAsync(record, 5, _now, ct));
        var listed = Assert.Single(await store.ListActiveAsync(_alice, _now, ct));
        var found = await store.FindAsync(record.Id, ct);

        Assert.Equal(record.Id, listed.Id);
        Assert.Equal(_alice, listed.Mailbox);
        Assert.Equal(record.Hash, listed.Hash);
        Assert.Equal(record.Label, listed.Label);
        Assert.NotNull(found);
        Assert.Null(found.RevokedAt);

        Assert.True(await store.RevokeAsync(record.Id, _now, ct));
        Assert.False(await store.RevokeAsync(record.Id, _now, ct));
        Assert.Empty(await store.ListActiveAsync(_alice, _now, ct));
        Assert.NotNull((await store.FindAsync(record.Id, ct))!.RevokedAt);
        Assert.Null(await store.FindAsync(Guid.NewGuid(), ct));
    }

    [Fact]
    public async Task Expired_credentials_are_not_active_and_do_not_count_against_the_cap()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PgMailboxCredentialStore(db.DataSource);
        Assert.True(await store.TryAddAsync(Record(_alice, expires: _now.AddMinutes(5)), 1, _now, ct));
        Assert.False(await store.TryAddAsync(Record(_alice), 1, _now, ct));

        var later = _now.AddMinutes(10);

        Assert.Empty(await store.ListActiveAsync(_alice, later, ct));
        Assert.True(await store.TryAddAsync(Record(_alice), 1, later, ct));
    }

    [Fact]
    public async Task The_cap_holds_under_concurrent_issues()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PgMailboxCredentialStore(db.DataSource);

        var results = await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => store.TryAddAsync(Record(_alice), 5, _now, ct)));

        Assert.Equal(5, results.Count(r => r));
        Assert.Equal(5, (await store.ListActiveAsync(_alice, _now, ct)).Count);
        Assert.True(await store.TryAddAsync(Record(new MailboxRef("bazaar.test", "bob")), 5, _now, ct));
    }

    [Fact]
    public async Task The_table_refuses_a_hash_of_the_wrong_size_and_holds_no_secret_column()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PgMailboxCredentialStore(db.DataSource);

        await Assert.ThrowsAnyAsync<PostgresException>(() =>
            store.TryAddAsync(Record(_alice) with { Hash = [1, 2, 3] }, 5, _now, ct));

        await using var cmd = db.DataSource.CreateCommand("SELECT column_name FROM information_schema.columns WHERE table_name = 'mail_builtin_credential'");
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var columns = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            columns.Add(reader.GetString(0));
        }

        Assert.DoesNotContain(columns, c => c.Contains("secret", StringComparison.OrdinalIgnoreCase) || c.Contains("password", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("hash", columns);
    }

    [Fact]
    public async Task The_authenticator_works_end_to_end_over_postgres()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var clock = new FakeTimeProvider(_now);
        var auth = IdentityMailboxAuthenticator.Create(
            new PgMailboxCredentialStore(db.DataSource), new MemorySecrets(), new MemoryAudit(), clock, new MailboxCredentialOptions(), NullLogger<IdentityMailboxAuthenticator>.Instance);

        var issue = await auth.IssueAsync(MailboxCredentialCaller.Owner, _alice, "laptop", TimeSpan.FromHours(1), ct);

        Assert.True((await auth.VerifyAsync(new MailboxAuthAttempt("alice@bazaar.test", issue.Secret, null), ct)).Succeeded);
        Assert.Same(MailboxAuthResult.Denied, await auth.VerifyAsync(new MailboxAuthAttempt("bob@bazaar.test", issue.Secret, null), ct));
        Assert.True(await auth.RevokeAsync(MailboxCredentialCaller.Owner, issue.CredentialId, ct));
        Assert.Same(MailboxAuthResult.Denied, await auth.VerifyAsync(new MailboxAuthAttempt("alice@bazaar.test", issue.Secret, null), ct));
    }

    private sealed class MemoryAudit : IIdentityAudit
    {
        public Task AppendAsync(string kind, string payloadJson, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class MemorySecrets : ISecretStore
    {
        private byte[]? _value;

        public Task PutAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretValue value, CancellationToken ct)
        {
            _value = value.Bytes.ToArray();
            return Task.CompletedTask;
        }

        public Task<SecretValue> GetAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretPurpose purpose, CancellationToken ct) =>
            _value is null ? Task.FromException<SecretValue>(new SecretNotFoundException("none")) : Task.FromResult(new SecretValue(_value));

        public Task DeleteAsync(SecretCaller caller, SecretScope scope, SecretName name, CancellationToken ct) => Task.CompletedTask;

        public Task CryptoEraseAsync(SecretCaller caller, AgentId agent, CancellationToken ct) => Task.CompletedTask;
    }
}
