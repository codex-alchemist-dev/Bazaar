using System.Text.Json;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.Recovery.Tests.Rig;

/// <summary>
/// One database, one stub model, one group chat with the owner and one agent, and a host process that the test can kill and start
/// again on the same database. Every test builds its own rig, so a kill in one test never touches another.
/// </summary>
public sealed class RecoveryRig(int leaseSeconds = 15) : IAsyncLifetime
{
    public const string DevToken = "rig-dev-token-0123456789abcdef";
    public const string FreeLlmKey = "freellmapi-rig-0123456789abcdef";

    public static readonly Guid OwnerId = new("0e2e0000-0000-4000-8000-0000000000a1");
    public static readonly Guid AgentId = new("0e2e0000-0000-4000-8000-0000000000a2");
    public static readonly Guid GcId = new("0e2e0000-0000-4000-8000-0000000000a3");

    private string _database = "";
    private string _admin = "";
    private string _dataRoot = "";
    private string[] _keys = [];
    private Dictionary<string, string> _env = [];

    public GatedModelServer Model { get; private set; } = null!;

    public RigHost Host { get; private set; } = null!;

    public NpgsqlDataSource Db { get; private set; } = null!;

    /// <summary>How many times the host has been started on this database.</summary>
    public int Starts { get; private set; }

    public async ValueTask InitializeAsync()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var source = await PgSource.GetSharedAsync();
        _admin = source.AdminConnectionString;
        _database = "rig_" + Guid.NewGuid().ToString("N");
        await using (var admin = new NpgsqlConnection(_admin))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{_database}\" TEMPLATE template0", admin);
            await create.ExecuteNonQueryAsync();
        }

        var connectionString = source.ConnectionStringFor(_database);
        _dataRoot = Path.Combine(Path.GetTempPath(), "bazaar-rig-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dataRoot);
        Model = await GatedModelServer.StartAsync();

        _env = new Dictionary<string, string>
        {
            ["BAZAAR_RIG_DB"] = connectionString,
            ["BAZAAR_RIG_DEV_TOKEN"] = DevToken,
            ["BAZAAR_RIG_FREELLM_KEY"] = FreeLlmKey,
            // No encrypted volume here: doc 63 section 8 allows that only in Development with the explicit, audited opt-out.
            ["DOTNET_ENVIRONMENT"] = "Development",
        };
        _keys =
        [
            $"--Bazaar:Host:DataRoot={_dataRoot}",
            "--Bazaar:Host:DataVolume:DevOptOut=true",
            "--Bazaar:Host:DatabaseConnectionReference=env:BAZAAR_RIG_DB",
            "--Bazaar:DevAuth:Enabled=true",
            "--Bazaar:Gc:AgentPost:RequireSoulBinding=false",
            "--Bazaar:DevAuth:TokenSecret=env:BAZAAR_RIG_DEV_TOKEN",
            $"--Bazaar:DevAuth:PrincipalId={OwnerId}",
            "--Bazaar:Gateway:FreeLlmApi:Enabled=true",
            $"--Bazaar:Gateway:FreeLlmApi:BaseUrl={Model.BaseUrl}",
            "--Bazaar:Gateway:FreeLlmApi:ApiKey=env:BAZAAR_RIG_FREELLM_KEY",
            $"--Bazaar:Gateway:FreeLlmApi:DefaultModel={GatedModelServer.Model}",
            $"--Bazaar:DevAgents:Agents:0:AgentId={AgentId}",
            // Short, real leases (doc 03 and doc 06 settings), so a test waits for expiry instead of rewriting it in the database.
            $"--Bazaar:Turns:LeaseSeconds={leaseSeconds}",
            $"--Bazaar:Jobs:LeaseSeconds={leaseSeconds}",
            "--Bazaar:RecoveryHook:SweepInterval=00:00:05",
        ];

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await RigHost.MigrateAsync(_keys, _env, cts.Token);
        Db = NpgsqlDataSource.Create(connectionString);
        await SeedAsync(cts.Token);
        await StartHostAsync(cts.Token);
    }

    /// <summary>Starts a host on the database. A start uses a fresh port unless <paramref name="samePort"/> is given, which a test needs when a connected client has to find the host again on its own.</summary>
    public async Task StartHostAsync(CancellationToken ct, int? samePort = null)
    {
        // GAPS.md row 3: a host start has been seen to exit (code 134) or hang before it listens, about one start in ten in the
        // cloud container. The rig prints that host's log and starts again, up to twice, so a flake in the host does not hide what a test checks.
        for (var attempt = 1; ; attempt++)
        {
            var port = samePort ?? RigHost.FreePort();
            try
            {
                Host = await RigHost.StartAsync(port, [.. _keys, $"--Bazaar:Host:Status:Port={port}"], _env, TimeSpan.FromSeconds(45), ct);
                Starts++;
                Console.Error.WriteLine($"Rig: start {Starts} keys:\n{KeyFiles()}");
                return;
            }
            catch (Exception ex) when (attempt <= 2 && (ex is TimeoutException || (ex is InvalidOperationException && ex.Message.StartsWith("The host exited", StringComparison.Ordinal))))
            {
                StartCrashes++;
                Console.Error.WriteLine("Rig: the host did not come up; starting it again.\n" + ex.Message);
            }
        }
    }

    /// <summary>How many host starts exited during startup and were retried (GAPS.md row 3).</summary>
    public int StartCrashes { get; private set; }

    /// <summary>Kills the running host without a drain, then starts a new one on the same database and waits until it is ready (which includes the startup sweep).</summary>
    public async Task KillAndRestartAsync(CancellationToken ct)
    {
        await Host.KillAsync();
        await StartHostAsync(ct);
    }

    public WireClient NewClient() => new(
        new WebSocketWireTransportFactory(Host.WireUri),
        new JsonWireCodec(),
        new InMemoryCursorStore(),
        new WireClientOptions { DeviceId = "rig-device", DeviceClass = "headless", ClientBuild = "0.0.0-rig", Credential = DevToken },
        TimeProvider.System);

    /// <summary>Writes the end of the running host's log to the test output, for a failing run.</summary>
    public string KeyFiles() => string.Join('\n', Directory.Exists(Path.Combine(_dataRoot, "keys"))
        ? Directory.GetFiles(Path.Combine(_dataRoot, "keys"), "*", SearchOption.AllDirectories).Select(f => $"{f} {new FileInfo(f).Length} {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))[..12]}")
        : ["no keys directory"]);

    public void DumpHostLog()
    {
        var lines = Host.Log.Split('\n');
        Console.Error.WriteLine("--- host log (last 80 lines) ---\n" + string.Join('\n', lines.TakeLast(80)));
        Console.Error.WriteLine("--- key files now ---\n" + KeyFiles());
    }

    public async Task<T> ScalarAsync<T>(string sql, params object[] args)
    {
        await using var cmd = Db.CreateCommand(sql);
        foreach (var a in args) cmd.Parameters.AddWithValue(a);
        var value = await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        return value is null or DBNull ? default! : (T)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    public async Task ExecuteAsync(string sql, params object[] args)
    {
        await using var cmd = Db.CreateCommand(sql);
        foreach (var a in args) cmd.Parameters.AddWithValue(a);
        await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Polls until <paramref name="condition"/> holds, or fails with <paramref name="what"/> and the host log.</summary>
    public async Task UntilAsync(Func<Task<bool>> condition, string what, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(250, TestContext.Current.CancellationToken);
        }

        throw new TimeoutException($"Not reached within {timeout}: {what}\n--- host log ---\n{Host.Log}");
    }

    /// <summary>Asserts the GC log has no hole: head, row count and distinct seqs agree, and the seqs are exactly 1..head.</summary>
    public async Task AssertGapFreeAsync(Guid gc)
    {
        var head = await ScalarAsync<long>("SELECT head_seq FROM gc WHERE gc_id = $1", gc);
        Assert.Equal(head, await ScalarAsync<long>("SELECT count(*) FROM gc_event WHERE gc_id = $1", gc));
        Assert.Equal(head, await ScalarAsync<long>("SELECT count(DISTINCT seq) FROM gc_event WHERE gc_id = $1 AND seq BETWEEN 1 AND $2", gc, head));
    }

    private async Task SeedAsync(CancellationToken ct)
    {
        await using var batch = Db.CreateBatch();
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc (gc_id, type_key, title, created_by) VALUES ($1, 'general', 'Recovery rig', $2)")
        {
            Parameters = { new() { Value = GcId }, new() { Value = OwnerId } },
        });
        foreach (var member in new[] { OwnerId, AgentId })
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0)")
            {
                Parameters = { new() { Value = GcId }, new() { Value = member } },
            });
        }

        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO agent (agent_id, name, state) VALUES ($1, 'Recovery rig agent', 'active') ON CONFLICT DO NOTHING")
        {
            Parameters = { new() { Value = AgentId } },
        });
        // The shipped default shift is Mon-Fri 09:00-17:00 (doc 09); the rig agent works round the clock so a run at any hour is the same run.
        foreach (var (key, json) in new[]
        {
            ("schedule.default_shift", "{\"days\":\"Mon-Sun\",\"start\":\"00:00\",\"end\":\"23:59\",\"tz\":\"UTC\"}"),
            ("schedule.default_curfew", "{}"),
        })
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand(
                "INSERT INTO setting (key, scope, scope_id, value, updated_by) VALUES ($1, 'install', '', $2::jsonb, 'recovery-rig') ON CONFLICT DO NOTHING")
            {
                Parameters = { new() { Value = key }, new() { Value = JsonSerializer.Serialize(json) } },
            });
        }

        await batch.ExecuteNonQueryAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (Host is not null) await Host.DisposeAsync();
        if (Model is not null) await Model.DisposeAsync();
        if (Db is not null) await Db.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        if (_admin.Length > 0)
        {
            try
            {
                await using var admin = new NpgsqlConnection(_admin);
                await admin.OpenAsync();
                await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)", admin);
                await drop.ExecuteNonQueryAsync();
            }
            catch (NpgsqlException)
            {
                // The shared test server is torn down at process exit anyway.
            }
        }

        try { Directory.Delete(_dataRoot, recursive: true); } catch (IOException) { } catch (ArgumentException) { }
    }
}
