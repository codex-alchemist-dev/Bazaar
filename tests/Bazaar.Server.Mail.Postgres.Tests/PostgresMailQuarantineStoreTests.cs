using System.Collections.Immutable;
using Bazaar.Server.Mail.Postgres;
using Bazaar.Server.Mail.Quarantine;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Mail.Postgres.Tests;

/// <summary>The mail migration that creates <c>mail_quarantine</c>, applied to a cloned test database.</summary>
public sealed class MailQuarantineDb : PgFixture, IAsyncLifetime
{
    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
        {
            return;
        }

        await base.InitializeAsync();
        var assembly = typeof(InMemoryMailQuarantineStore).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(name => name.EndsWith(".Sql.components.mail.0022_mail_quarantine.sql", StringComparison.Ordinal));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
        await using var command = DataSource.CreateCommand(await reader.ReadToEndAsync());
        await command.ExecuteNonQueryAsync();
    }
}

public sealed class PostgresMailQuarantineStoreTests(MailQuarantineDb db) : IClassFixture<MailQuarantineDb>
{
    private static MailQuarantineEntry Entry(string messageId, DateTimeOffset at) => new(
        Guid.CreateVersion7(), new MailboxRef("example.org", "agent-01"), "backend-1", messageId, "example.net",
        ImmutableArray.Create(QuarantineReason.AuthenticationFailed, QuarantineReason.ScamSuspected), "spf=fail;dkim=none;dmarc=none", at);

    [Fact]
    public async Task An_entry_round_trips_as_metadata_and_a_repeated_message_id_is_held_once()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var store = new PostgresMailQuarantineStore(db.DataSource);
        var at = DateTimeOffset.Parse("2026-11-30T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var entry = Entry("<scam-1@example.net>", at);

        Assert.True(await store.AddAsync(entry, TestContext.Current.CancellationToken));
        Assert.False(await store.AddAsync(Entry("<scam-1@example.net>", at), TestContext.Current.CancellationToken));

        Assert.Equal(1, await store.CountHeldAsync(TestContext.Current.CancellationToken));
        var held = Assert.Single(await store.ListHeldAsync(10, TestContext.Current.CancellationToken));
        Assert.Equal(entry.Id, held.Id);
        Assert.Equal(entry.Reasons, held.Reasons);
        Assert.Equal("example.net", held.SenderDomain);
        Assert.Equal(at, held.ReceivedAt);
    }

    [Fact]
    public void The_migration_stores_no_body_subject_or_link_column()
    {
        var assembly = typeof(InMemoryMailQuarantineStore).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(name => name.EndsWith(".0022_mail_quarantine.sql", StringComparison.Ordinal));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
        var table = reader.ReadToEnd().Split("CREATE TABLE mail_quarantine", 2)[1].Split(");", 2)[0];

        Assert.DoesNotContain("body", table, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("subject", table, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("link", table, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("reason_codes", table, StringComparison.Ordinal);
    }
}
