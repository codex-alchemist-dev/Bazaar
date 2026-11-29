namespace Bazaar.Server.Setup.Probes;

/// <summary>What a PostgreSQL server reports about itself. <see cref="VersionNum"/> is <c>server_version_num</c> (for example 180001).</summary>
public sealed record PostgresServerReading(int VersionNum, bool PgvectorAvailable);

/// <summary>Reads the PostgreSQL server's version and whether the pgvector extension can be installed or is. Read-only.</summary>
public interface IPostgresServerReader
{
    Task<PostgresServerReading> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>The schema state of the database against the migration files in this build.</summary>
public enum SetupSchemaState
{
    Current,
    Behind,
    Ahead,
}

/// <summary>Compares the database with this build's migration files without changing anything. Supplied by the server host, which owns the file list.</summary>
public interface ISchemaStateReader
{
    Task<SetupSchemaState> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>Whether this process holds the running-instance lock. Supplied by the server host.</summary>
public interface IInstanceLockReader
{
    bool IsHeld { get; }
}

/// <summary>One role's providers and how many are usable.</summary>
public sealed record ProviderRoleReading(string Role, int Registered, int Usable);

/// <summary>The provider roles (doc 03) and what each provider reports. Supplied by the server host, which owns the report.</summary>
public interface IProviderRoleReader
{
    IReadOnlyList<ProviderRoleReading> Read();
}

/// <summary>Answers whether a URL answers at all. Any HTTP reply counts, including a refusal: reachable is not the same as authorised.</summary>
public interface IReachabilityClient
{
    Task<bool> IsReachableAsync(Uri url, TimeSpan limit, CancellationToken cancellationToken);
}
