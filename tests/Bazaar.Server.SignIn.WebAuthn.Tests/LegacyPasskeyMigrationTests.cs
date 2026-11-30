using System.Security.Cryptography;
using Bazaar.Server.SignIn.WebAuthn.Credentials;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.SignIn.WebAuthn.Tests;

/// <summary>
/// Migration <c>0002</c>: the legacy Fido2-era <c>passkey_credential</c> rows move into <c>webauthn_credential</c>. The ordering and the
/// guard are checked always; the row conversion runs against Postgres only when <c>BAZAAR_TEST_PG</c> is set.
/// </summary>
public sealed class LegacyPasskeyMigrationSqlTests
{
    [Fact]
    public void The_copy_is_embedded_after_the_table_it_writes_to()
    {
        var names = WebAuthnMigrations.Ordered().Select(m => m.Name).ToArray();

        Assert.Equal(["sign_in_webauthn.0001_webauthn_credential.sql", "sign_in_webauthn.0002_migrate_passkey_credential.sql"], names);
    }

    [Fact]
    public void The_copy_is_guarded_skips_bad_rows_and_never_drops_the_legacy_table()
    {
        var sql = WebAuthnMigrations.Sql("0002_migrate_passkey_credential.sql");

        Assert.Contains("to_regclass('passkey_credential') IS NOT NULL", sql, StringComparison.Ordinal);
        Assert.Contains("octet_length(c.public_key) = 77", sql, StringComparison.Ordinal);
        Assert.Contains("ON CONFLICT DO NOTHING", sql, StringComparison.Ordinal);
        Assert.Contains("'migrated passkey'", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("DROP TABLE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DELETE FROM", sql, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>The Postgres side of migration <c>0002</c>. Runs only when <c>BAZAAR_TEST_PG</c> is set; otherwise the tests skip.</summary>
public sealed class PostgresLegacyPasskeyMigrationTests(WebAuthnDb db) : IClassFixture<WebAuthnDb>
{
    private static readonly byte[] _spkiHeader = Convert.FromHexString("3059301306072a8648ce3d020106082a8648ce3d030107034200");
    private static readonly byte[] _coseHeader = Convert.FromHexString("a5010203262001215820");
    private static readonly byte[] _coseMid = Convert.FromHexString("225820");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] Cose(byte[] x, byte[] y) => [.. _coseHeader, .. x, .. _coseMid, .. y];

    private static byte[] Spki(byte[] x, byte[] y) => [.. _spkiHeader, 4, .. x, .. y];

    private static async Task InsertLegacyAsync(NpgsqlDataSource data, Guid id, Guid human, byte[] credentialId, byte[] publicKey, long signCount, bool revoked)
    {
        await using var cmd = data.CreateCommand(
            "INSERT INTO passkey_credential (id, human_id, credential_id, public_key, sign_count, revoked_at) VALUES ($1, $2, $3, $4, $5, $6)");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = human });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = credentialId });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = publicKey });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = signCount });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = revoked ? DateTimeOffset.UnixEpoch : null });
        await cmd.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task Live_legacy_rows_become_spki_credentials_and_bad_rows_are_skipped()
    {
        Assert.SkipUnless(WebAuthnDb.Enabled, "BAZAAR_TEST_PG is not set: no test PostgreSQL available.");
        await using var legacy = db.DataSource.CreateCommand("""
            CREATE TABLE passkey_credential (
                id uuid PRIMARY KEY, human_id uuid NOT NULL, credential_id bytea NOT NULL UNIQUE, public_key bytea NOT NULL,
                sign_count bigint NOT NULL DEFAULT 0, created_at timestamptz NOT NULL DEFAULT now(), revoked_at timestamptz)
            """);
        await legacy.ExecuteNonQueryAsync(Ct);

        var human = Guid.NewGuid();
        // A real P-256 point, so the migrated key is one the .NET parser accepts.
        using var device = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var q = device.ExportParameters(includePrivateParameters: false).Q;
        var x = q.X!;
        var y = q.Y!;
        var live = Guid.NewGuid();
        var credentialId = RandomNumberGenerator.GetBytes(32);
        await InsertLegacyAsync(db.DataSource, live, human, credentialId, Cose(x, y), 5, revoked: false);
        await InsertLegacyAsync(db.DataSource, Guid.NewGuid(), human, RandomNumberGenerator.GetBytes(32), Cose(x, y), 0, revoked: true);
        await InsertLegacyAsync(db.DataSource, Guid.NewGuid(), human, RandomNumberGenerator.GetBytes(32), new byte[10], 0, revoked: false);
        await InsertLegacyAsync(db.DataSource, Guid.NewGuid(), human, RandomNumberGenerator.GetBytes(32), [.. new byte[77]], 0, revoked: false);
        await InsertLegacyAsync(db.DataSource, Guid.NewGuid(), human, RandomNumberGenerator.GetBytes(32), Cose(x, y), 4294967296L, revoked: false);

        var sql = WebAuthnMigrations.Sql("0002_migrate_passkey_credential.sql");
        await using (var run = db.DataSource.CreateCommand(sql))
        {
            await run.ExecuteNonQueryAsync(Ct);
        }

        await using var read = db.DataSource.CreateCommand(
            "SELECT principal_id, public_key, sign_count, label, revoked_at IS NULL FROM webauthn_credential WHERE credential_id = $1");
        read.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = credentialId });
        await using (var reader = await read.ExecuteReaderAsync(Ct))
        {
            Assert.True(await reader.ReadAsync(Ct));
            Assert.Equal(human, reader.GetGuid(0));
            var key = (byte[])reader[1];
            Assert.Equal(Spki(x, y), key);
            Assert.Equal(5, reader.GetInt64(2));
            Assert.Equal("migrated passkey", reader.GetString(3));
            Assert.True(reader.GetBoolean(4));
        }

        // The migrated key is a real P-256 SubjectPublicKeyInfo: the .NET parser accepts it.
        using (var ecdsa = ECDsa.Create())
        {
            ecdsa.ImportSubjectPublicKeyInfo(Spki(x, y), out _);
        }

        await using var count = db.DataSource.CreateCommand("SELECT count(*) FROM webauthn_credential");
        Assert.Equal(2L, await count.ExecuteScalarAsync(Ct));
        Assert.Equal(5L, await CountLegacyAsync(db.DataSource));

        // A second run adds nothing: every row is already there.
        await using var again = db.DataSource.CreateCommand(sql);
        await again.ExecuteNonQueryAsync(Ct);
        await using var recount = db.DataSource.CreateCommand("SELECT count(*) FROM webauthn_credential");
        Assert.Equal(2L, await recount.ExecuteScalarAsync(Ct));
    }

    private static async Task<long> CountLegacyAsync(NpgsqlDataSource data)
    {
        await using var cmd = data.CreateCommand("SELECT count(*) FROM passkey_credential");
        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }
}
