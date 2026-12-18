using System.Text.Json;
using Bazaar.Server.Coding.GuestHost;
using Bazaar.Server.Coding.GuestHost.Tests;
using Bazaar.Server.CodingPermissions;
using Bazaar.Server.CodingRunner;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmTransport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Host.Tests.Coding;

/// <summary>
/// The coding harness composed by the real host (<c>AddBazaarHostApplication</c>, every component in <c>distribution.json</c>), with a real guest
/// agent behind a real channel directory: the guest ports resolve to the module's types, no coding tool is left without a binding, and the real
/// tool runner runs <c>shell</c>, <c>patch</c> and <c>run_checks</c> in the guest. Needs a migrated test database in
/// <c>BAZAAR_CODING_HOST_TEST_DB</c> (the dev database made by <c>scripts/dev/up.sh</c> works, with its data folder in <c>BAZAAR_CODING_HOST_TEST_DATA</c> so the host key file matches the database); skipped without it.
/// </summary>
public sealed class CodingGuestHostCompositionTests
{
    private const string _dbEnv = "BAZAAR_CODING_HOST_TEST_DB";
    private const string _dataEnv = "BAZAAR_CODING_HOST_TEST_DATA";

    // The dev agent that scripts/dev/up.sh seeds, so the agent-state and policy lookups find a real, unfrozen agent.
    private static readonly Guid _devAgent = Guid.Parse("00000000-0000-7000-8000-000000000002");

    private static ServiceCollection Compose(GuestHostRig rig)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
            ["Bazaar:Host:DataRoot"] = Environment.GetEnvironmentVariable(_dataEnv) ?? Path.Combine(rig.BaseDir, "data"),
            ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + _dbEnv,
            ["Bazaar:DevAuth:Enabled"] = "true",
            ["Bazaar:DevAuth:TokenSecret"] = "env:" + _dbEnv,
            ["Coding:Harness:Enabled"] = "true",
            ["Coding:Harness:Git:AppNoreplyEmail"] = "bot@noreply.example.test",
            ["Coding:Harness:Repo"] = GuestHostRig.RepoId,
            ["Coding:Harness:Checks:Commands:0:Tool"] = "build",
            ["Coding:Harness:Checks:Commands:0:Kind"] = "Build",
            ["Coding:Harness:Checks:Commands:0:Argv:0"] = "test",
            ["Coding:Harness:Checks:Commands:0:Argv:1"] = "-f",
            ["Coding:Harness:Checks:Commands:0:Argv:2"] = "README.md",
        });
        builder.Services.AddBazaarHostApplication(builder.Configuration);
        var services = new ServiceCollection { builder.Services };
        // The VM store and the work share are the parts this test supplies; everything else is the host's own composition.
        services.Replace(ServiceDescriptor.Singleton<IAgentVmLookup>(new ListedVms(rig.VmId, "vm-test")));
        services.Replace(ServiceDescriptor.Singleton<IScopedMountStore>(new ListedMounts(rig.WorkspaceMount())));
        services.Replace(ServiceDescriptor.Singleton<IGuestMountLayoutProvider>(new LocalGuestLayout(rig.Share)));
        services.Replace(ServiceDescriptor.Singleton<Bazaar.Server.CodingGit.IWorkShareLayout>(new Bazaar.Server.CodingGit.Fakes.FixedWorkShareLayout(rig.Share, rig.Passport)));
        services.Replace(ServiceDescriptor.Singleton<ICodingWorktreeDirectory>(rig.Worktrees));
        return services;
    }

    [Fact]
    public async Task The_real_host_binds_the_guest_ports_and_the_runner_runs_shell_patch_and_checks_in_the_guest()
    {
        var db = Environment.GetEnvironmentVariable(_dbEnv);
        Assert.SkipWhen(OperatingSystem.IsWindows() || string.IsNullOrEmpty(db), "Needs a Unix host and " + _dbEnv + ".");
        await using var rig = await GuestHostRig.StartAsync(agentId: _devAgent);
        Environment.SetEnvironmentVariable(_dbEnv, db);
        var services = Compose(rig);
        await using var sp = services.BuildServiceProvider();
        sp.GetRequiredService<GuestChannelRegistry>().Register(rig.VmId, rig.AgentId.ToString("D"), "vm-test", GuestOs.Linux, rig.Channel);

        Assert.IsType<DirectoryGuestWorktreeSource>(sp.GetRequiredService<IGuestWorktreeSource>());
        Assert.IsType<GuestCheckSubjectSource>(sp.GetRequiredService<ICheckSubjectSource>());
        var handlers = sp.GetServices<ICodingToolHandler>().Select(h => h.Name).ToHashSet();
        Assert.Contains("shell", handlers);
        Assert.Contains("run_checks", handlers);
        Assert.Contains("patch", handlers);

        // The kill switch fails closed until its state is read; the host does this at start.
        await sp.GetRequiredService<Bazaar.Server.Security.KillSwitch.KillSwitchEngine>().WaitUntilStateLoadedAsync(TestContext.Current.CancellationToken);
        var runner = sp.GetRequiredService<ICodingToolRunner>();
        CodingToolCall Call(string tool, string json) =>
            new(rig.AgentId.ToString("D"), Guid.NewGuid().ToString("D"), tool, JsonElement.Parse(json), "agent", SessionTaint.None, ToolSessionRole.Actor, rig.Key);
        var ct = TestContext.Current.CancellationToken;

        var shell = await runner.RunAsync(Call("shell", """{"command":"pwd"}"""), ct);
        Assert.True(shell.Status == CodingToolStatus.Ok, shell.Message + shell.Output);
        Assert.Contains(rig.Worktree.Path, shell.Output);

        var patch = await runner.RunAsync(Call("patch", JsonSerializer.Serialize(new { patch_text = "*** Begin Patch\n*** Add File: src/new.txt\n+hello\n*** Update File: README.md\n@@\n-hello\n+HELLO\n*** End Patch" })), ct);
        Assert.True(patch.Status == CodingToolStatus.Ok, patch.Message + patch.Output);
        Assert.Equal("hello\n", await File.ReadAllTextAsync(Path.Combine(rig.Worktree.Path, "src", "new.txt"), ct));
        Assert.Equal("HELLO\n", await File.ReadAllTextAsync(Path.Combine(rig.Worktree.Path, "README.md"), ct));

        var checks = await runner.RunAsync(Call("run_checks", "{}"), ct);
        Assert.True(checks.Status == CodingToolStatus.Ok, checks.Message + checks.Output);
        Assert.Contains("\"verdict\":\"pass\"", checks.Output);
    }
}
