using Npgsql;
using Testcontainers.PostgreSql;

namespace Bazaar.Testing.Postgres;

/// <summary>Raised when no PostgreSQL is reachable; the message says how to provide one.</summary>
public sealed class PgUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The PostgreSQL server a test run uses. <c>BAZAAR_TEST_PG</c> (a connection string, as set by the CI service
/// container or a locally installed server) wins; otherwise a Testcontainers pgvector container is started.
/// Shared per process and torn down at process exit.
/// </summary>
public sealed class PgSource : IAsyncDisposable
{
    public const string EnvConnectionString = "BAZAAR_TEST_PG";
    public const string EnvImage = "BAZAAR_TEST_PG_IMAGE";
    // 18 is the previous major and 19 the current one; CI runs both legs by setting BAZAAR_TEST_PG (or BAZAAR_TEST_PG_IMAGE).
    public const string DefaultImage = "pgvector/pgvector:pg19";

    /// <summary>
    /// True on Windows without <c>BAZAAR_TEST_PG</c>: hosted Windows runners cannot run Linux containers, so database
    /// tests there wait for a locally installed server (docs/design/34, <c>test.ci.windows_db_job</c> = false).
    /// Linux never counts as unsupported; a missing database there must fail loudly.
    /// </summary>
    public static bool IsUnsupportedHost =>
        OperatingSystem.IsWindows()
        && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvConnectionString))
        && ManagedPostgres.FindBinDirectory() is null;

    private static readonly Lazy<Task<PgSource>> _sharedLazy = new(StartAsync);

    private readonly PostgreSqlContainer? _container;
    private readonly ManagedPostgres? _managed;

    private PgSource(string adminConnectionString, string origin, PostgreSqlContainer? container, ManagedPostgres? managed = null)
    {
        AdminConnectionString = adminConnectionString;
        Origin = origin;
        _container = container;
        _managed = managed;
    }

    /// <summary>Connection string for the maintenance database (<c>postgres</c>); used to create and drop databases.</summary>
    public string AdminConnectionString { get; }

    /// <summary>"BAZAAR_TEST_PG" or "testcontainers", for logs and failure messages.</summary>
    public string Origin { get; }

    /// <summary>The per-process shared source. Starts on first use.</summary>
    public static Task<PgSource> GetSharedAsync() => _sharedLazy.Value;

    /// <summary>Builds a connection string for <paramref name="database"/> on the same server and credentials.</summary>
    public string ConnectionStringFor(string database, bool pooling = true)
    {
        Interlocked.Increment(ref _databasesServed);
        return ConnectionStringBuilderFor(database, pooling);
    }

    private static long _databasesServed;

    private string ConnectionStringBuilderFor(string database, bool pooling) =>
        new NpgsqlConnectionStringBuilder(AdminConnectionString) { Database = database, Pooling = pooling, MaxPoolSize = _maxPoolSize }.ConnectionString;

    /// <summary>
    /// Timeouts for a shared, heavily loaded test server. The defaults (15 s to connect, 30 s per command) are tuned for a quiet
    /// server; on a busy self-hosted runner a command that is only waiting for CPU time exceeds them and a whole class fails with
    /// "Timeout during reading attempt". These are failure ceilings, not delays: a healthy command returns at once.
    /// </summary>
    private const int _connectTimeoutSeconds = 60;
    private const int _commandTimeoutSeconds = 180;

    /// <summary>
    /// Per-class pool cap. Many test classes run at once, each with its own pool; the 100 default lets a few of them exhaust the
    /// server's connection slots, and connection waits then surface as timeouts.
    /// </summary>
    private const int _maxPoolSize = 20;

    private static NpgsqlConnectionStringBuilder WithTimeouts(NpgsqlConnectionStringBuilder builder)
    {
        builder.Timeout = _connectTimeoutSeconds;
        builder.CommandTimeout = _commandTimeoutSeconds;
        return builder;
    }

    private static async Task<PgSource> StartAsync()
    {
        var env = Environment.GetEnvironmentVariable(EnvConnectionString);
        PgSource source;
        if (!string.IsNullOrWhiteSpace(env))
        {
            var admin = WithTimeouts(new NpgsqlConnectionStringBuilder(env) { Database = "postgres", Pooling = false });
            source = new PgSource(admin.ConnectionString, EnvConnectionString, container: null);
        }
        else if (OperatingSystem.IsWindows() && ManagedPostgres.FindBinDirectory() is { } bin)
        {
            // Windows cannot run Linux containers on hosted runners, so use a server started from local PostgreSQL binaries.
            var managed = await ManagedPostgres.StartAsync(bin).ConfigureAwait(false);
            var admin = WithTimeouts(new NpgsqlConnectionStringBuilder(managed.ConnectionString) { Database = "postgres", Pooling = false });
            source = new PgSource(admin.ConnectionString, "managed", container: null, managed);
        }
        else
        {
            var image = Environment.GetEnvironmentVariable(EnvImage);
            var container = new PostgreSqlBuilder(string.IsNullOrWhiteSpace(image) ? DefaultImage : image).Build();
            try
            {
                await container.StartAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new PgUnavailableException(
                    $"No test PostgreSQL: {EnvConnectionString} is not set and Testcontainers could not start a container " +
                    "(is a Docker daemon running?). Set BAZAAR_TEST_PG to a PostgreSQL 18 or 19 connection string, " +
                    "for example 'Host=localhost;Username=postgres;Password=...'.", ex);
            }

            var admin = WithTimeouts(new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = "postgres", Pooling = false });
            source = new PgSource(admin.ConnectionString, "testcontainers", container);
        }

        try
        {
            await using var conn = new NpgsqlConnection(source.AdminConnectionString);
            await conn.OpenAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await source.DisposeAsync().ConfigureAwait(false);
            throw new PgUnavailableException($"Test PostgreSQL from {source.Origin} is not reachable: {ex.Message}", ex);
        }

        // The count of databases that tests actually cloned is the "DB tests ran" figure; print it so a run shows it.
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            Console.Error.WriteLine($"[bazaar-test-pg] origin={source.Origin}; test databases created={Interlocked.Read(ref _databasesServed)}");
            DisposeWithin(() => source.DisposeAsync(), _exitDisposeBudget);
        };
        return source;
    }

    /// <summary>How long process exit may spend stopping the container. The test runner kills a process still alive 10 seconds after its run.</summary>
    private static readonly TimeSpan _exitDisposeBudget = TimeSpan.FromSeconds(4);

    /// <summary>
    /// Runs <paramref name="dispose"/> and waits for it at most <paramref name="budget"/>. Returns false when it ran out of time or threw.
    /// An exit handler that waits without a bound keeps a finished test process alive until the runner force-closes it
    /// and reports a failed run with every test passed (the same hazard as the template drop in <c>PgTemplate</c>).
    /// </summary>
    public static bool DisposeWithin(Func<ValueTask> dispose, TimeSpan budget)
    {
        ArgumentNullException.ThrowIfNull(dispose);
        try
        {
            return Task.Run(() => dispose().AsTask()).Wait(budget);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
            await _container.DisposeAsync().ConfigureAwait(false);
        if (_managed is not null)
            await _managed.DisposeAsync().ConfigureAwait(false);
    }
}
