using System.Diagnostics;
using System.Runtime.CompilerServices;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Gateway;
using Bazaar.Server.Git;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Setup;
using Bazaar.Server.WhatIf;
using Bazaar.Setup.Naming;
using Bazaar.Testing.Postgres;
using Cdax.Setup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// A What If run on a real host graph (docs/design/26 "What If production bindings", PROPOSED): the Postgres store and quota ledger, the Time Machine
/// fork, the sandbox VM port as a process-guest row, the real guest agent as a child process, the harness tool loop, the host-side ref pusher through the
/// LibGit2 transport to a local bare repository, and the report in the GC log. Only the model (a scripted gateway) and the git credential (a dummy; the
/// remote is a local path) are stand-ins. It proves the host side; a hypervisor, vsock and isolation are not shown.
/// </summary>
public sealed class WhatIfSandboxEndToEndTests
{
    private const string _dbEnv = "BAZAAR_HOST_WHATIFSB_TEST_DB";
    private const string _tokenEnv = "BAZAAR_HOST_WHATIFSB_TEST_TOKEN";
    private const string _kekEnv = "BAZAAR_HOST_WHATIFSB_TEST_KEK";
    private const string _plan = """
        {"schemaVersion":1,"install":{"companyName":"Example","companySlug":"example"},
         "custody":{"kekProvider":"env","kekRef":"env:BAZAAR_HOST_WHATIFSB_TEST_KEK"},
         "owner":{"displayName":"Owner"},"backups":{"acknowledgeNoTarget":true},"company":{"source":"blank"}}
        """;

    private static readonly string[] _identity = ["-c", "user.name=t", "-c", "user.email=t@invalid", "-c", "init.defaultBranch=main", "-c", "commit.gpgsign=false"];

    private static string Git(string cwd, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in _identity.Concat(args))
            start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var output = p.StandardOutput.ReadToEnd();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)} failed: {error}");
        return output.Trim();
    }

    private static bool Available(string program, string argument)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(program, argument) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
            p!.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static string? GuestAgentDll()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Bazaar.slnx")))
            dir = dir.Parent;
        if (dir is null)
            return null;
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var dll = Path.Combine(dir.FullName, "src", "Bazaar.Guest.Agent", "bin", configuration, "net11.0", "Bazaar.Guest.Agent.dll");
        return File.Exists(dll) ? dll : null;
    }

    /// <summary>Per branch: the first call writes a file, the second finishes, the third is the review. Every call is recorded.</summary>
    private sealed class ScriptedGateway : IModelGateway
    {
        private int _calls;

        public List<ModelRequest> Requests { get; } = [];

        public async IAsyncEnumerable<ModelEvent> CallAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var n = Interlocked.Increment(ref _calls);
            // Each branch makes three calls: write, finish, review.
            IEnumerable<ModelEvent> events = ((n - 1) % 3) switch
            {
                0 => ToolCall("w", "write_file", """{"path":"hello.txt","content":"hello from the sandbox\n"}"""),
                1 => ToolCall("f", "finish", """{"summary":"wrote hello.txt"}"""),
                _ => [new ModelEvent.TextDelta("{\"band\":\"low\"}"), new ModelEvent.UsageReported(new GatewayTokenUsage(40, 0, 0, 0, 5, 0)), new ModelEvent.Done(StopReason.EndTurn, "m")],
            };
            foreach (var e in events)
                yield return e;
            await Task.CompletedTask;
        }

        public Task<EmbeddingResult> EmbedAsync(EmbeddingRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        private static IEnumerable<ModelEvent> ToolCall(string id, string name, string args) =>
        [
            new ModelEvent.ToolCallStart(id, name),
            new ModelEvent.ToolCallArgsDelta(id, args),
            new ModelEvent.ToolCallEnd(id),
            new ModelEvent.UsageReported(new GatewayTokenUsage(100, 0, 0, 0, 20, 0)),
            new ModelEvent.Done(StopReason.ToolUse, "m"),
        ];
    }

    /// <summary>The remote is a local path, which asks for no login; the lease only has to exist.</summary>
    private sealed class DummyCredentialSource : IGitCredentialSource
    {
        public Task<GitCredential> LeaseAsync(RepoRef repo, GitOperation operation, CancellationToken cancellationToken) =>
            Task.FromResult(new GitCredential("x-access-token", "not-used", DateTimeOffset.UtcNow.AddMinutes(5)));
    }

    private static async Task<long> CountAsync(NpgsqlDataSource ds, string sql, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand(sql);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }

    [Fact]
    public async Task A_what_if_run_goes_from_the_fork_through_a_process_guest_sandbox_to_a_pushed_ref_and_a_report()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The process guest needs a Linux host.");
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "No test PostgreSQL available.");
        Assert.SkipUnless(Available("git", "--version") && Available("unshare", "--mount true"), "git or unshare is not available.");
        var agent = GuestAgentDll();
        Assert.SkipWhen(agent is null, "The guest agent is not built.");
        var ct = TestContext.Current.CancellationToken;

        var root = Path.Combine(Path.GetTempPath(), "bazaar-whatif-sb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        // The company's repository: one commit, a bare remote cloned from it.
        var source = Path.Combine(root, "source");
        Directory.CreateDirectory(source);
        Git(source, "init", "--quiet");
        File.WriteAllText(Path.Combine(source, "README.md"), "base\n");
        Git(source, "add", "-A");
        Git(source, "commit", "--quiet", "-m", "base");
        var baseCommit = Git(source, "rev-parse", "HEAD");
        var remote = Path.Combine(root, "remote.git");
        Git(root, "clone", "--quiet", "--bare", source, remote);

        await using var db = await PgTestDatabase.CreateAsync("hostwhatifsb", (_, _) => Task.CompletedTask, ct);
        var dataRoot = Path.Combine(root, "data");
        Directory.CreateDirectory(dataRoot);
        var agentsRoot = Path.Combine(root, "vm-agents");
        Environment.SetEnvironmentVariable(_dbEnv, db.ConnectionString);
        Environment.SetEnvironmentVariable(_tokenEnv, "dev-secret-for-whatif-sandbox-test");
        Environment.SetEnvironmentVariable(_kekEnv, Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
        try
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
                    ["Bazaar:Host:DataRoot"] = dataRoot,
                    ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + _dbEnv,
                    ["Bazaar:DevAuth:Enabled"] = "true",
                    ["Bazaar:DevAuth:TokenSecret"] = "env:" + _tokenEnv,
                    ["VmMounts:AgentsRoot"] = agentsRoot,
                    ["Vms:ProcessGuest:Enabled"] = "true",
                    ["Vms:ProcessGuest:AcknowledgeNoIsolation"] = "true",
                    ["Vms:ProcessGuest:AgentCommand"] = agent,
                    ["Vms:ProcessGuest:ProvisionSandboxes"] = "true",
                    ["Bazaar:WhatIf:Host:RepoPath"] = "/mnt/bazaar/workspace/repo",
                    ["Bazaar:WhatIf:Host:CiCommand:0"] = "sh",
                    ["Bazaar:WhatIf:Host:CiCommand:1"] = "-c",
                    ["Bazaar:WhatIf:Host:CiCommand:2"] = "grep -q hello hello.txt",
                    ["Bazaar:WhatIf:Host:GuestWait"] = "00:00:45",
                    ["Bazaar:WhatIf:Host:GuestPoll"] = "00:00:00.200",
                    ["Bazaar:WhatIf:Harness:SourceRepoPath"] = source,
                    ["Bazaar:WhatIf:Harness:Models:0"] = "test/scripted",
                    ["Bazaar:WhatIf:Push:CheckoutPath"] = Path.Combine(root, "push-checkout"),
                    ["Bazaar:WhatIf:Push:RemoteUrl"] = remote,
                    ["Bazaar:WhatIf:Push:Repository"] = "owner/name",
                }.WithMount(dataRoot))
                .AddKekHostConfig()
                .Build();

            var output = new StringWriter();
            Assert.True(0 == await MigrateSubcommand.RunAsync([], output, configuration, ct), output.ToString());

            var gateway = new ScriptedGateway();
            var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
            builder.Configuration.AddConfiguration(configuration);
            builder.Services.AddBazaarHostApplication(builder.Configuration);
            builder.Services.Replace(ServiceDescriptor.Singleton<IModelGateway>(gateway));
            builder.Services.Replace(ServiceDescriptor.Singleton<IGitCredentialSource>(new DummyCredentialSource()));
            using var host = builder.Build();

            var loaded = SetupPlanLoader.Load(_plan, Bazaar.Server.Setup.Host.RegistrySetupSettingCatalog.Known, BazaarSetupNaming.Options);
            Assert.True(loaded.ExitCode == SetupExitCode.Ok, string.Join("; ", loaded.Issues.Select(i => i.Path + ": " + i.Message)));
            var applied = await host.Services.GetRequiredService<SetupApplier>().ApplyAsync(
                new SetupApplyRequest(loaded.Plan!, loaded.PlanHash!, SetupEntryPath.Cli, "operator-test"), ct);
            Assert.True(applied.ExitCode == SetupExitCode.Ok, string.Join("; ", applied.Issues.Select(i => i.Path + ": " + i.Message)));

            // The live GC the run forks from: one general chat the owner is in.
            var owner = await host.Services.GetRequiredService<Bazaar.Server.Setup.FirstRun.IFirstRunOwner>().GetOwnerPrincipalIdAsync(ct);
            Assert.NotNull(owner);
            var liveGc = Guid.CreateVersion7();
            await using (var batch = db.DataSource.CreateBatch())
            {
                batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc (gc_id, type_key, title, created_by) VALUES ($1, 'general', 'Live', $2)")
                { Parameters = { new() { Value = liveGc }, new() { Value = owner!.Value } } });
                batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0)")
                { Parameters = { new() { Value = liveGc }, new() { Value = owner.Value } } });
                await batch.ExecuteNonQueryAsync(ct);
            }

            await host.StartAsync(ct);
            try
            {
                var engine = host.Services.GetRequiredService<WhatIfEngine>();
                var result = await engine.RunAsync(
                    new WhatIfRequest("test-decision", liveGc, 0, MetricSpec.Default, [new WhatIfBranch("add-hello", ["Create hello.txt that says hello."]), new WhatIfBranch("add-hello-again", ["Create hello.txt that says hello again."])]),
                    ct);

                Assert.True(result.State == WhatIfRunState.Completed, $"state {result.State}: {result.AbortReason} {result.Report}");
                Assert.Equal(2, result.Ranking.Count);
                Assert.All(result.Ranking, ranked =>
                {
                    Assert.True(ranked.Measurement.CiPassed);
                    Assert.Equal(ReviewBand.Low, ranked.Measurement.Review);
                    Assert.True(ranked.Measurement.DiffLines >= 1);
                    // 100 + 20 for the write call, 100 + 20 for finish, 40 + 5 for the review.
                    Assert.Equal(285, ranked.Measurement.Tokens);
                });

                // The model was called as the system agent, with the fixed tools for the tasks and none for the reviews.
                Assert.All(gateway.Requests, r => Assert.Equal("bazaar-what-if", r.AgentId));
                Assert.Equal(6, gateway.Requests.Count);
                Assert.Empty(gateway.Requests[2].Tools);
                Assert.Empty(gateway.Requests[5].Tools);

                // Each sandbox ref is on the remote with the file, on top of the base commit; the default branch is untouched.
                foreach (var branch in new[] { "add-hello", "add-hello-again" })
                {
                    var refName = $"sandbox/what-if/{result.RunId:N}/{branch}";
                    Assert.Equal("hello from the sandbox", Git(remote, "show", $"refs/heads/{refName}:hello.txt"));
                    Assert.Equal(baseCommit, Git(remote, "rev-parse", $"refs/heads/{refName}~1"));
                }

                Assert.Equal(baseCommit, Git(remote, "rev-parse", "refs/heads/main"));

                // Teardown: both sandbox rows are retired and their shares are gone; the quota was taken twice and not refunded.
                Assert.Equal(0L, await CountAsync(db.DataSource, "SELECT count(*) FROM environment_vm WHERE state <> 'Retired'", ct));
                Assert.Equal(2L, await CountAsync(db.DataSource, "SELECT count(*) FROM environment_vm WHERE state = 'Retired'", ct));
                Assert.Empty(Directory.EnumerateDirectories(agentsRoot).SelectMany(d => Directory.EnumerateDirectories(d, "work")));
                Assert.Equal(2L, await CountAsync(db.DataSource, "SELECT count(*) FROM what_if_quota_grant WHERE refunded_at IS NULL", ct));

                // The run is stored as completed, one row per branch.
                Assert.Equal(2L, await CountAsync(db.DataSource, "SELECT count(*) FROM what_if_run WHERE status = 'Completed'", ct));
            }
            finally
            {
                await host.StopAsync(CancellationToken.None);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(_dbEnv, null);
            Environment.SetEnvironmentVariable(_tokenEnv, null);
            Environment.SetEnvironmentVariable(_kekEnv, null);
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
