using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Client.ServerE2E.Tests;

/// <summary>
/// One real <c>Bazaar.Server.Host</c> process for the test class (docs/design/34, the headless client against a live server):
/// a throwaway PostgreSQL database migrated by the host's own <c>migrate</c> command, a fake model source, and one group chat
/// that the owner and one agent belong to. The host runs as a separate process, exactly as the operator runs it, so
/// <c>Program.cs</c> and its composition are under test, not a copy of them.
/// </summary>
public class RealServerFixture : PgFixture, IAsyncLifetime
{
    private const string _dbEnv = "BAZAAR_E2E_DB";
    private const string _tokenEnv = "BAZAAR_E2E_TOKEN";
    private const string _keyEnv = "BAZAAR_E2E_KEY";

    private readonly StringBuilder _hostOutput = new();
    private Process? _host;
    private FakeModelUpstream? _upstream;
    private string? _dataRoot;
    private Dictionary<string, string> _environment = [];

    /// <summary>
    /// True for a host that starts with no company at all: no development token, no seeded group chat or agent, the passkey sign-in on
    /// (doc 45, a first install). The default is the seeded host with the development token that the other tests use.
    /// </summary>
    protected virtual bool FreshCompany => false;

    /// <summary>Extra environment for the host, for a test class that needs an optional component on (for example <c>Cdax__Modules__talent-pool-http__Enabled</c>).</summary>
    protected virtual IReadOnlyDictionary<string, string> ExtraEnvironment => new Dictionary<string, string>();

    /// <summary>Called once the data root exists and before the host starts, for a test class that needs a file under it (for example a setup step's host configuration).</summary>
    protected virtual void PrepareDataRoot(string dataRoot)
    {
    }

    /// <summary>The host's data root, a throwaway folder removed with the fixture.</summary>
    public string DataRoot => _dataRoot ?? throw new InvalidOperationException("The fixture is not initialised.");

    /// <summary>The port the host listens on.</summary>
    public int Port { get; private set; }

    /// <summary>The page origin the passkey ceremony runs under: the relying-party id <c>localhost</c> (doc 32 section 4).</summary>
    public string Origin => $"http://localhost:{Port}";

    /// <summary>The dev token the client presents as its sign-in credential.</summary>
    public string Token { get; } = "e2e-" + Guid.NewGuid().ToString("N");

    /// <summary>The HTTP address of the running host.</summary>
    public Uri HttpUri { get; private set; } = null!;

    /// <summary>The socket address of the running host.</summary>
    public Uri SocketUri { get; private set; } = null!;

    /// <summary>The group chat the owner and the agent share. Its type is <c>dm</c>, so the agent is woken by every owner message without a mention.</summary>
    public Guid GcId { get; } = Guid.CreateVersion7();

    /// <summary>The principal the dev token signs in as. A GUID principal id is used as is by the dev authenticator.</summary>
    public Guid OwnerId { get; } = Guid.CreateVersion7();

    /// <summary>The agent's principal id.</summary>
    public Guid AgentId { get; } = Guid.CreateVersion7();

    /// <summary>The fake model source the host calls.</summary>
    public FakeModelUpstream Upstream => _upstream ?? throw new InvalidOperationException("The fixture is not initialised.");

    /// <summary>Everything the host process has written so far, for failure messages.</summary>
    public string HostOutput
    {
        get
        {
            lock (_hostOutput)
            {
                return _hostOutput.ToString();
            }
        }
    }

    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
        {
            return;
        }

        await base.InitializeAsync();
        _upstream = await FakeModelUpstream.StartAsync();
        _dataRoot = Path.Combine(Path.GetTempPath(), "bazaar-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dataRoot);
        PrepareDataRoot(_dataRoot);

        var port = Port = FreePort();
        var environment = new Dictionary<string, string>
        {
            [_dbEnv] = ConnectionString,
            [_tokenEnv] = Token,
            [_keyEnv] = "freellmapi-e2e-key",
            ["Bazaar__Host__DataRoot"] = _dataRoot,
            ["DOTNET_ENVIRONMENT"] = "Development",
            ["Bazaar__Host__DataVolume__DevOptOut"] = "true",
            ["Bazaar__Host__DatabaseConnectionReference"] = "env:" + _dbEnv,
            ["Bazaar__Host__Status__Port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["signin__enabled"] = "true",
            // The agent here has no Soul, so its posts are allowed unbound (as in the end-to-end harness).
            ["Bazaar__Gc__AgentPost__RequireSoulBinding"] = "false",
            ["Bazaar__DevAuth__Enabled"] = "true",
            ["Bazaar__DevAuth__TokenSecret"] = "env:" + _tokenEnv,
            ["Bazaar__DevAuth__PrincipalId"] = OwnerId.ToString("D"),
            ["Bazaar__Gateway__FreeLlmApi__Enabled"] = "true",
            ["Bazaar__Gateway__FreeLlmApi__BaseUrl"] = _upstream.BaseUrl.ToString(),
            ["Bazaar__Gateway__FreeLlmApi__ApiKey"] = "env:" + _keyEnv,
            ["Bazaar__Gateway__FreeLlmApi__DefaultModel"] = "fake/e2e-model",
            ["Bazaar__DevAgents__Agents__0__AgentId"] = AgentId.ToString("D"),
        };

        if (FreshCompany)
        {
            foreach (var key in environment.Keys.Where(k => k.StartsWith("Bazaar__DevAuth__", StringComparison.Ordinal) || k.StartsWith("Bazaar__DevAgents__", StringComparison.Ordinal)).ToList())
            {
                environment.Remove(key);
            }

            // The first agent takes its model from the Claude lane over the scripted OpenAI-compatible source (doc 45 section 1.15, doc 05).
            environment["Bazaar__Gateway__ClaudeLane__Enabled"] = "true";
            environment["Bazaar__Gateway__ClaudeLane__PooledModels__0"] = "fake/e2e-model";
            environment["signin__rpId"] = "localhost";
            environment["signin__webauthn__origins"] = Origin;
        }

        foreach (var (key, value) in ExtraEnvironment)
        {
            environment[key] = value;
        }

        _environment = environment;
        var migrate = StartHost(environment, "migrate");
        await migrate.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(2));
        Assert.True(migrate.ExitCode == 0, "The host's migrate command failed:\n" + HostOutput);

        if (!FreshCompany)
        {
            await SeedAsync();
        }

        _host = StartHost(environment);
        await WaitUntilReadyAsync(port);
        SocketUri = new Uri($"ws://127.0.0.1:{port}/ws");
        HttpUri = new Uri($"http://127.0.0.1:{port}/");
    }

    /// <summary>Runs one of the host's operator commands (for example <c>enrol-code</c>) against the same database and settings, and returns its exit code and standard output.</summary>
    public async Task<(int ExitCode, string Output)> RunHostCommandAsync(params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(HostLocator.HostAssembly())!,
        };
        start.ArgumentList.Add(HostLocator.HostAssembly());
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var (key, value) in _environment)
        {
            start.Environment[key] = value;
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(2));
        return (process.ExitCode, await output + await error);
    }

    /// <summary>Stops the host and starts it again on the same database and port, the way an operator restarts it after setup.</summary>
    public async Task RestartHostAsync()
    {
        if (_host is { HasExited: false })
        {
            _host.Kill(entireProcessTree: true);
            await _host.WaitForExitAsync();
        }

        _host?.Dispose();
        lock (_hostOutput)
        {
            _hostOutput.Clear();
        }

        _host = StartHost(_environment);
        await WaitUntilReadyAsync(Port);
    }

    public new async ValueTask DisposeAsync()
    {
        if (_host is { HasExited: false })
        {
            _host.Kill(entireProcessTree: true);
            await _host.WaitForExitAsync();
        }

        _host?.Dispose();
        if (_upstream is not null)
        {
            await _upstream.DisposeAsync();
        }

        if (_dataRoot is not null && Directory.Exists(_dataRoot))
        {
            try
            {
                Directory.Delete(_dataRoot, recursive: true);
            }
            catch (IOException)
            {
                // A late log write can still hold a file; the temp folder is cleaned by the OS.
            }
        }

        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    private async Task SeedAsync()
    {
        var owner = OwnerId;
        await using var connection = await DataSource.OpenConnectionAsync();
        await ExecAsync(connection, "INSERT INTO gc (gc_id, type_key, title, created_by) VALUES ($1, 'dm', 'e2e', $2)", GcId, owner);
        await ExecAsync(connection, "INSERT INTO human (id, display_name, role, status) VALUES ($1, 'E2E Owner', 'owner', 'active') ON CONFLICT DO NOTHING", owner);
        foreach (var member in new[] { owner, AgentId })
        {
            await ExecAsync(connection, "INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0)", GcId, member);
        }

        // The turn runner wakes only an agent that has a row in agent and is on shift. The shipped default shift is Mon-Fri 09:00-17:00 with a
        // curfew, so without these rows the agent is "Resting (off shift)" whenever the suite runs outside office hours (as the end-to-end harness does).
        await ExecAsync(connection, "INSERT INTO agent (agent_id, name, state) VALUES ($1, 'E2E Agent', 'active') ON CONFLICT DO NOTHING", AgentId);
        foreach (var (key, json) in new[]
        {
            ("schedule.default_shift", "{\"days\":\"Mon-Sun\",\"start\":\"00:00\",\"end\":\"23:59\",\"tz\":\"UTC\"}"),
            ("schedule.default_curfew", "{}"),
        })
        {
            await ExecAsync(connection, "INSERT INTO setting (key, scope, scope_id, value, updated_by) VALUES ($1, 'install', '', $2::jsonb, 'e2e-harness') ON CONFLICT DO NOTHING", key, System.Text.Json.JsonSerializer.Serialize(json));
        }
    }

    private static async Task ExecAsync(NpgsqlConnection connection, string sql, params object[] args)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var arg in args)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = arg });
        }

        await command.ExecuteNonQueryAsync();
    }

    private Process StartHost(IReadOnlyDictionary<string, string> environment, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(HostLocator.HostAssembly())!,
        };
        start.ArgumentList.Add(HostLocator.HostAssembly());
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var (key, value) in environment)
        {
            start.Environment[key] = value;
        }

        // The migrate command reads BAZAAR__-prefixed variables, so hand it the same settings under that prefix.
        if (arguments is ["migrate"])
        {
            foreach (var (key, value) in environment.Where(pair => pair.Key.StartsWith("Bazaar__", StringComparison.Ordinal)))
            {
                start.Environment["BAZAAR__" + key] = value;
            }
        }

        var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) => Append(e.Data);
        process.ErrorDataReceived += (_, e) => Append(e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private void Append(string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (_hostOutput)
        {
            _hostOutput.AppendLine(line);
        }
    }

    private async Task WaitUntilReadyAsync(int port)
    {
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < deadline)
        {
            if (_host!.HasExited)
            {
                Assert.Fail($"The host exited with code {_host.ExitCode} before it was ready:\n{HostOutput}");
            }

            try
            {
                using var response = await http.GetAsync("/health/ready");
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
                // Not listening yet.
            }

            await Task.Delay(250);
        }

        Assert.Fail("The host was not ready within 90 seconds:\n" + HostOutput);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

internal static class HostLocator
{
    /// <summary>The built host assembly: <c>src/Bazaar.Server.Host/bin/&lt;config&gt;/&lt;tfm&gt;/Bazaar.Server.Host.dll</c> next to this test's own output layout.</summary>
    public static string HostAssembly()
    {
        var baseDir = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var tfm = baseDir.Name;
        var config = baseDir.Parent!.Name;
        for (var dir = baseDir; dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Bazaar.Server.Host", "bin", config, tfm, "Bazaar.Server.Host.dll");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("Bazaar.Server.Host.dll was not found; build the solution before running this test.");
    }
}
