using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// One running Bazaar for the whole class: an empty Postgres database migrated by the host's own <c>migrate</c> command, a keyless
/// stub model, one seeded group chat with the owner and one agent, and the real server process on a loopback port.
/// </summary>
public class EndToEndFixture : IAsyncLifetime
{
    public const string DevToken = "e2e-dev-token-0123456789abcdef";
    public const string FreeLlmKey = "freellmapi-e2e-0123456789abcdef";

    public static readonly Guid OwnerId = new("0e2e0000-0000-4000-8000-000000000001");

    /// <summary>The board and Vault the intake module is configured for (docs/design/12, "Agent task creation (intake)").</summary>
    public static readonly Guid IntakeProjectId = new("0e2e0000-0000-4000-8000-0000000003a1");

    /// <inheritdoc cref="IntakeProjectId"/>
    public static readonly Guid IntakeVaultId = new("0e2e0000-0000-4000-8000-0000000003a2");

    /// <summary>The board the dispatch module serves (docs/design/12, "Dispatch of unassigned Ready cards").</summary>
    public static readonly Guid DispatchProjectId = new("0e2e0000-0000-4000-8000-0000000003b1");

    /// <summary>The board the revive module serves, and Dispatch too, so a card handed back to Ready is offered again (docs/design/12, "Resume of stalled In progress cards").</summary>
    public static readonly Guid ReviveProjectId = new("0e2e0000-0000-4000-8000-0000000003c1");

    /// <summary>One agent and one group chat that a single test owns, so tests that run in parallel never share a wake loop, inbox or log.</summary>
    public sealed record Lane(Guid AgentId, Guid GcId);

    private static readonly string[] _laneNames = ["smoke-answer", "smoke-meter", "accept-fix", "accept-weaken", "board", "intake-a", "intake-b", "digest-general", "digest-dm", "coding", "dispatch-a", "dispatch-b", "signin-chat", "signin-chat-2", "budget-wake", "budget-turn", "guard-a", "guard-b", "guard-reset", "loop-a", "loop-b", "loop-tool", "loop-wake", "loop-poll", "own-cards", "revive-a", "revive-b", "anchor-project", "anchor-general", "handover-cycle", "callin", "callin-two", "planning-a", "planning-b", "onboarding", "review-eng", "review-rev", "cover-primary", "cover-cover", "team-a", "team-b", "team-c", "vacation-ada", "vacation-cody", "vacation-eve", "attach-view", "realloop-a", "realloop-b", "realloop-c", "vote-a", "vote-b", "vote-c", "callin-primary", "callin-cover", "callin-general", "vote-d", "approval-chat", "blind-reviewer", "forge-lines"];

    /// <summary>The lane named <paramref name="name"/>. The host seeds the policy of every lane and the fixture the rows.</summary>
    public static Lane LaneOf(string name)
    {
        var index = Array.IndexOf(_laneNames, name);
        if (index < 0)
        {
            throw new ArgumentException("Unknown lane " + name, nameof(name));
        }

        return new Lane(
            new Guid($"0e2e0000-0000-4000-8000-0000000001{index:00}"),
            new Guid($"0e2e0000-0000-4000-8000-0000000002{index:00}"));
    }

    /// <summary>The connection string of the fixture's own database, for a test that opens it as another program would (the server TUI).</summary>
    public string ConnectionString { get; private set; } = "";

    private string _database = "";
    private string _admin = "";
    private string _dataRoot = "";

    /// <summary>The host's HTTP and wire port, known before <see cref="ExtraKeys"/> runs.</summary>
    protected int Port { get; private set; }

    /// <summary>
    /// True (the default) when the host takes the dev bearer token (<c>Bazaar:DevAuth</c>, local development only). A subclass that
    /// proves real sign-in turns it off, so the only way in is a signed access token (doc 32 section 5).
    /// </summary>
    protected virtual bool UseDevAuth => true;

    /// <summary>
    /// True (the default) when the harness writes its lanes (group chats, members, agents) straight into the schema and lists the agents
    /// under <c>Bazaar:DevAgents</c>. A subclass that proves the setup routes creates the company through them instead (GAPS.md gap 2).
    /// </summary>
    protected virtual bool SeedsLanes => true;

    /// <summary>
    /// True (the default) when the harness writes the round-the-clock <c>schedule.default_shift</c> and an empty curfew. A subclass that
    /// proves the shift cycle turns it off and writes its own window in <see cref="SeedExtraAsync"/>.
    /// </summary>
    protected virtual bool SeedsAlwaysOnShift => true;

    /// <summary>Runs after the schema is migrated and before the company is seeded, with the host's keys and environment: a subclass runs the setup plan here.</summary>
    protected virtual Task AfterMigrateAsync(NpgsqlDataSource db, IReadOnlyList<string> keys, IReadOnlyDictionary<string, string> env, CancellationToken ct) => Task.CompletedTask;

    /// <summary>Keys that can only be known once <see cref="AfterMigrateAsync"/> has run, such as the id of an owner that setup created. Added to the start, not to <c>migrate</c>.</summary>
    protected virtual IEnumerable<string> LateKeys() => [];

    /// <summary>The host's data root, once the fixture has started.</summary>
    protected string DataRoot => _dataRoot;

    /// <summary>Command-line keys a subclass adds to the host's configuration. Called after <see cref="PrepareAsync"/>.</summary>
    protected virtual IEnumerable<string> ExtraKeys() => [];

    /// <summary>Environment variables a subclass adds to the host process.</summary>
    protected virtual IEnumerable<KeyValuePair<string, string>> ExtraEnvironment() => [];

    /// <summary>Runs before the keys are built, for a subclass that has to create folders or repositories first.</summary>
    protected virtual Task PrepareAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>Runs after the database is migrated and the company rows are seeded, before the host starts.</summary>
    protected virtual Task SeedExtraAsync(NpgsqlDataSource db, CancellationToken ct) => Task.CompletedTask;

    public StubModelServer Model { get; private set; } = null!;

    /// <summary>
    /// A real OpenAI-compatible model the host is pointed at instead of the stub, when <c>BAZAAR_E2E_LIVE_MODEL</c> is set to
    /// <c>&lt;base url&gt;|&lt;model id&gt;</c> (a llama.cpp or Ollama server on loopback, docs/design/05 "local"). Null for the normal, scripted run.
    /// </summary>
    public static LiveModelTarget? LiveModel { get; } = LiveModelTarget.FromEnvironment();

    /// <summary>The reason shown when a live-model test does not run.</summary>
    public const string LiveModelSkipReason = "Set " + LiveModelTarget.Variable + "=<loopback base url>|<model id> to run against a real local model.";

    public HostProcess Host { get; private set; } = null!;

    private string[] _hostKeys = [];
    private Dictionary<string, string> _hostEnv = new();

    /// <summary>
    /// Kills the host process the hard way (no graceful stop, as a crash or power cut would) and starts a new one on the same port, database
    /// and data root. Lets a test prove that state the host keeps in Postgres survives a restart.
    /// </summary>
    public async Task RestartHostAsync(CancellationToken ct)
    {
        await Host.DisposeAsync();
        Host = await HostProcess.StartAsync(Port, _hostKeys, _hostEnv, TimeSpan.FromSeconds(90), ct);
    }

    public NpgsqlDataSource Db { get; private set; } = null!;

    /// <summary>True when nothing was started because this host has no test PostgreSQL (Windows without BAZAAR_TEST_PG).</summary>
    public bool Unsupported { get; private set; }

    /// <summary>Skips the calling test when <see cref="Unsupported"/>.</summary>
    public void RequireRunning() => Assert.SkipWhen(Unsupported, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    public async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
        {
            Unsupported = true;
            return;
        }

        var source = await PgSource.GetSharedAsync();
        _admin = source.AdminConnectionString;
        _database = "e2e_" + Guid.NewGuid().ToString("N");
        await using (var admin = new NpgsqlConnection(_admin))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{_database}\" TEMPLATE template0", admin);
            await create.ExecuteNonQueryAsync();
        }

        var connectionString = source.ConnectionStringFor(_database);
        ConnectionString = connectionString;
        _dataRoot = Path.Combine(Path.GetTempPath(), "bazaar-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dataRoot);
        Model = await StubModelServer.StartAsync();

        using var prepareCts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await PrepareAsync(prepareCts.Token);
        var port = HostProcess.FreePort();
        Port = port;
        var env = new Dictionary<string, string>
        {
            ["BAZAAR_E2E_DB"] = connectionString,
            ["BAZAAR_E2E_DEV_TOKEN"] = DevToken,
            ["BAZAAR_E2E_FREELLM_KEY"] = FreeLlmKey,
            // The harness has no encrypted volume: doc 63 section 8 allows that only in Development with the explicit, audited opt-out.
            ["DOTNET_ENVIRONMENT"] = "Development",
        };
        string[] keys =
        [
            $"--Bazaar:Host:DataRoot={_dataRoot}",
            "--Bazaar:Host:DataVolume:DevOptOut=true",
            "--Bazaar:Host:DatabaseConnectionReference=env:BAZAAR_E2E_DB",
            $"--Bazaar:Host:Status:Port={port}",
            .. (UseDevAuth
                ? (string[])["--Bazaar:DevAuth:Enabled=true", "--Bazaar:DevAuth:TokenSecret=env:BAZAAR_E2E_DEV_TOKEN", $"--Bazaar:DevAuth:PrincipalId={OwnerId}"]
                : ["--Bazaar:DevAuth:Enabled=false"]),
            // Stand-in (GAPS.md): the harness agent has no Soul, so posts are allowed unbound.
            "--Bazaar:Gc:AgentPost:RequireSoulBinding=false",
            .. GatewayKeys(),
            // The agent lease is 2 minutes by default and is renewed once per step, so a local model that takes longer than that for one call loses its lease and the
            // recovery sweep abandons the turn (seen with a 7B model on 4 CPU cores). A live-model run lengthens it; a real install with a local runtime must do the same.
            .. (LiveModel is null || string.Equals(Environment.GetEnvironmentVariable("BAZAAR_E2E_LEASE_SECONDS"), "default", StringComparison.OrdinalIgnoreCase) ? Array.Empty<string>() : ["--Bazaar:Turns:LeaseSeconds=" + (Environment.GetEnvironmentVariable("BAZAAR_E2E_LEASE_SECONDS") ?? "1200")]),
            $"--Bazaar:Intake:ProjectId={IntakeProjectId}",
            $"--Bazaar:Intake:VaultId={IntakeVaultId}",
            // Agents start chats and hand cards over in the GC (doc 93 section 10); the tools are off in behaviour until this is set.
            "--Bazaar:TeamChat:Enabled=true",
            // Health collection every minute (the floor), so a test sees seeded guard trips and cards in the health report.
            "--Bazaar:Health:CollectIntervalMinutes=1",
            // Ward and quota signals are opt-in twice: the attribution rule (default None) and the signal list (doc 25, PROPOSED).
            "--Bazaar:Health:WardAttribution=OpenCards",
            "--Bazaar:Health:MoraleSignals:0=blocked_share",
            "--Bazaar:Health:MoraleSignals:1=reopened_tasks",
            "--Bazaar:Health:MoraleSignals:2=vote_reversals",
            "--Bazaar:Health:MoraleSignals:3=loop_guard_trips",
            "--Bazaar:Health:MoraleSignals:4=ward_admissions",
            "--Bazaar:Health:MoraleSignals:5=quota_stops",
            "--Bazaar:Dispatch:Enabled=true",
            $"--Bazaar:Dispatch:ProjectIds:0={DispatchProjectId}",
            $"--Bazaar:Dispatch:ProjectIds:1={ReviveProjectId}",
            "--Bazaar:Dispatch:PassInterval=00:00:01",
            // Short gaps so a stalled card is re-woken and handed back inside a test: wake after 4 s idle, hand back 20 s after the first wake and 2 wakes.
            "--Bazaar:Revive:Enabled=true",
            $"--Bazaar:Revive:ProjectIds:0={ReviveProjectId}",
            "--Bazaar:Revive:PassInterval=00:00:01",
            "--Bazaar:Revive:IdleGap=00:00:04",
            "--Bazaar:Revive:MaxGap=00:00:04",
            "--Bazaar:Revive:ReassignAfter=00:00:20",
            "--Bazaar:Revive:MinResumesBeforeReassign=2",
            "--Bazaar:Revive:MaxResumesPerAgentPerHour=20",
            "--Bazaar:Revive:MaxResumesPerCardPerDay=20",
            .. (SeedsLanes ? _laneNames.Select((n, i) => $"--Bazaar:DevAgents:Agents:{i}:AgentId={LaneOf(n).AgentId}") : []),
            .. ExtraKeys(),
        ];
        foreach (var (key, value) in ExtraEnvironment())
        {
            env[key] = value;
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await HostProcess.MigrateAsync(keys, env, cts.Token);

        Db = NpgsqlDataSource.Create(connectionString);
        await AfterMigrateAsync(Db, keys, env, cts.Token);
        if (SeedsLanes) await SeedCompanyAsync(cts.Token);
        await SeedExtraAsync(Db, cts.Token);

        _hostKeys = [.. keys, .. LateKeys()];
        _hostEnv = env;
        Host = await HostProcess.StartAsync(port, _hostKeys, env, TimeSpan.FromSeconds(90), cts.Token);
    }

    /// <summary>
    /// Stand-in for "create a company": today no wire request, HTTP route or setup step creates a group chat or an agent, so the
    /// harness writes the one GC and its two members straight into the schema. See GAPS.md, gap 2.
    /// </summary>
    private async Task SeedCompanyAsync(CancellationToken ct)
    {
        await using var batch = Db.CreateBatch();
        foreach (var name in _laneNames)
        {
            var lane = LaneOf(name);
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc (gc_id, type_key, title, created_by) VALUES ($1, $4, $2, $3)")
            {
                // A lane whose name ends in -dm is a direct message (doc 01 gc_type dm); every other lane is a general chat.
                Parameters = { new() { Value = lane.GcId }, new() { Value = "Smoke test " + name }, new() { Value = OwnerId }, new() { Value = name.EndsWith("-dm", StringComparison.Ordinal) ? "dm" : name == "anchor-project" ? "project" : "general" } },
            });
            foreach (var member in new[] { OwnerId, lane.AgentId })
            {
                batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0)")
                {
                    Parameters = { new() { Value = lane.GcId }, new() { Value = member } },
                });
            }

            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO agent (agent_id, name, state) VALUES ($1, $2, 'active') ON CONFLICT DO NOTHING")
            {
                Parameters = { new() { Value = lane.AgentId }, new() { Value = "Smoke " + name } },
            });
        }

        // The shipped default shift is Mon-Fri 09:00-17:00 with a 23:00-07:00 curfew (doc 09), so without this the harness agent
        // is "Resting (off shift)" and never wakes whenever the suite runs outside office hours. The harness runs the agent round the clock.
        foreach (var (key, json) in SeedsAlwaysOnShift ? new[]
        {
            ("schedule.default_shift", "{\"days\":\"Mon-Sun\",\"start\":\"00:00\",\"end\":\"23:59\",\"tz\":\"UTC\"}"),
            ("schedule.default_curfew", "{}"),
        } : [])
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand(
                "INSERT INTO setting (key, scope, scope_id, value, updated_by) VALUES ($1, 'install', '', $2::jsonb, 'e2e-harness') ON CONFLICT DO NOTHING")
            {
                Parameters = { new() { Value = key }, new() { Value = System.Text.Json.JsonSerializer.Serialize(json) } },
            });
        }

        await batch.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The gateway source keys: FreeLLMAPI pointed at the stub (or at a live model), or, for a live model through <c>local-runtime</c>, that source alone.</summary>
    private string[] GatewayKeys() => LiveModel is { ThroughLocalRuntime: true } live
        ?
        [
            "--Bazaar:Gateway:LocalRuntime:Enabled=true",
            $"--Bazaar:Gateway:LocalRuntime:BaseUrl={live.BaseUrl}",
            $"--Bazaar:Gateway:LocalRuntime:Models:0={live.ModelId}",
            "--Bazaar:Gateway:LocalRuntime:TimeoutSeconds=600",
        ]
        :
        [
            "--Bazaar:Gateway:FreeLlmApi:Enabled=true",
            $"--Bazaar:Gateway:FreeLlmApi:BaseUrl={LiveModel?.BaseUrl ?? Model.BaseUrl}",
            "--Bazaar:Gateway:FreeLlmApi:ApiKey=env:BAZAAR_E2E_FREELLM_KEY",
            $"--Bazaar:Gateway:FreeLlmApi:DefaultModel={LiveModel?.ModelId ?? StubModelServer.Model}",
        ];

    public virtual async ValueTask DisposeAsync()
    {
        if (Unsupported) return;
        if (Host is not null) await Host.DisposeAsync();
        if (Model is not null) await Model.DisposeAsync();
        if (Db is not null) await Db.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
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

        try { Directory.Delete(_dataRoot, recursive: true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }
}
