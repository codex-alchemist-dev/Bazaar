using System.Security.Cryptography;
using Bazaar.Components.ManagedPostgres.Secrets;
using Npgsql;

namespace Bazaar.Components.ManagedPostgres;

/// <summary>
/// Creates the application role and the <c>bazaar_app</c> group it belongs to (doc 42 section 6.4 and 6.8). The role has the least privilege a
/// login can have: no superuser, create-database, create-role, replication or row-security bypass. The statements are idempotent, so running
/// <c>storage bootstrap</c> again repairs a role that is missing and never changes a password that is already sealed.
/// </summary>
public static class ApplicationRoleProvisioner
{
    /// <summary>The group the schema migrations grant to (they create it with a guarded CREATE ROLE, so creating it first is safe).</summary>
    public const string GroupRole = "bazaar_app";

    /// <summary>Ensures the group and the login exist, with a password sealed in <paramref name="store"/>. Returns true when a password was set.</summary>
    public static async Task<bool> EnsureAsync(string ownerConnectionString, string roleName, IManagedRolePasswordStore store, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(roleName);
        ArgumentNullException.ThrowIfNull(store);
        if (!store.IsUsable)
        {
            return false;
        }

        await using var connection = new NpgsqlConnection(ownerConnectionString);
        await connection.OpenAsync(cancellationToken);

        await ExecuteFormatAsync(connection, "SELECT format('CREATE ROLE %I NOLOGIN', @r) WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = @r)", GroupRole, null, cancellationToken);

        var existing = await store.LoadAsync(cancellationToken);
        var password = existing ?? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var exists = await ScalarAsync(connection, "SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = @r)", roleName, cancellationToken);
        if (!exists)
        {
            await ExecuteFormatAsync(connection, "SELECT format('CREATE ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD %L', @r, @p)", roleName, password, cancellationToken);
        }
        else if (existing is null)
        {
            // A role without a sealed password (an earlier run stopped between the two steps): set the new password so the two agree.
            await ExecuteFormatAsync(connection, "SELECT format('ALTER ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD %L', @r, @p)", roleName, password, cancellationToken);
        }

        // Seal first would leave a role nobody can log in as if the process stopped; saving after creating leaves a role the next run repairs above.
        if (existing is null)
        {
            await store.SaveAsync(password, cancellationToken);
        }

        await ExecuteFormatAsync(connection, "SELECT format('GRANT %I TO %I', 'bazaar_app', @r)", roleName, null, cancellationToken);
        return existing is null;
    }

    private static async Task<bool> ScalarAsync(NpgsqlConnection connection, string sql, string role, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("r", role);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task ExecuteFormatAsync(NpgsqlConnection connection, string formatSql, string role, string? password, CancellationToken cancellationToken)
    {
        string? statement;
        await using (var build = new NpgsqlCommand(formatSql, connection))
        {
            build.Parameters.AddWithValue("r", role);
            if (password is not null)
            {
                build.Parameters.AddWithValue("p", password);
            }

            statement = (string?)await build.ExecuteScalarAsync(cancellationToken);
        }

        if (statement is null)
        {
            return;
        }

        await using var run = new NpgsqlCommand(statement, connection);
        await run.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Gives the group role data access to the objects no migration addressed (doc 42 section 6.8). It runs as the owner at the end of every
    /// <c>migrate</c>. An object whose ACL is NULL has never had a GRANT or REVOKE, so it gets the least a running host needs: select, insert,
    /// update and delete on a table, select on a view, usage on a sequence. An object a migration did address, for example the audit log or the
    /// secret store after <c>REVOKE ALL ... FROM bazaar_app</c>, is left exactly as the migration wrote it. No DDL, TRUNCATE, REFERENCES or TRIGGER right is ever granted.
    /// </summary>
    public const string GrantUnaddressedSql = """
        DO $grant$
        DECLARE r record;
        BEGIN
            FOR r IN SELECT nspname FROM pg_namespace WHERE nspname NOT LIKE 'pg\_%' AND nspname <> 'information_schema' LOOP
                EXECUTE format('GRANT USAGE ON SCHEMA %I TO bazaar_app', r.nspname);
            END LOOP;
            FOR r IN
                SELECT n.nspname, c.relname, c.relkind
                FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relacl IS NULL AND c.relkind IN ('r', 'p', 'v', 'm', 'S')
                  AND n.nspname NOT LIKE 'pg\_%' AND n.nspname <> 'information_schema'
                  AND NOT (c.relispartition)
            LOOP
                IF r.relkind IN ('r', 'p') THEN
                    EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON %I.%I TO bazaar_app', r.nspname, r.relname);
                ELSIF r.relkind IN ('v', 'm') THEN
                    EXECUTE format('GRANT SELECT ON %I.%I TO bazaar_app', r.nspname, r.relname);
                ELSE
                    EXECUTE format('GRANT USAGE, SELECT, UPDATE ON SEQUENCE %I.%I TO bazaar_app', r.nspname, r.relname);
                END IF;
            END LOOP;
        END
        $grant$;
        """;

    /// <summary>Runs <see cref="GrantUnaddressedSql"/> on an owner connection. Does nothing when the group role does not exist (the role is created by <c>storage bootstrap</c>).</summary>
    public static async Task GrantUnaddressedAsync(string ownerConnectionString, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        await using var connection = new NpgsqlConnection(ownerConnectionString);
        await connection.OpenAsync(cancellationToken);
        if (!await ScalarAsync(connection, "SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = @r)", GroupRole, cancellationToken))
        {
            return;
        }

        await using var command = new NpgsqlCommand(GrantUnaddressedSql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
