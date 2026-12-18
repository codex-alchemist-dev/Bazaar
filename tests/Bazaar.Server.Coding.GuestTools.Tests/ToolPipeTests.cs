using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Bazaar.Guest.Agent;

namespace Bazaar.Server.Coding.GuestTools.Tests;

/// <summary>
/// The Windows guest's tools pipe (doc 17 "In-VM bazaar command"): only the agent's own user may open it, network logons are denied, and no
/// other process can take its name while the agent runs. The ACL is a Windows object, so these run on a Windows host only.
/// </summary>
public sealed class ToolPipeTests
{
    [Fact]
    public async Task The_pipe_admits_only_the_agents_user_and_denies_network_logons()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Named pipe ACLs exist on Windows only.");
        if (OperatingSystem.IsWindows())
            await AssertAclAsync();
    }

    [Fact]
    public async Task A_second_server_cannot_take_the_pipe_name_while_the_agent_holds_it()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "First-instance pipes exist on Windows only.");
        var name = "bz-first-" + Guid.NewGuid().ToString("N")[..12];
        await using var first = ToolSocketServer.TryStartPipe(name, new OutboundQueue(), TextWriter.Null);
        Assert.NotNull(first);

        var log = new StringWriter();
        await using var second = ToolSocketServer.TryStartPipe(name, new OutboundQueue(), log);

        Assert.Null(second);
        Assert.Contains("already taken", log.ToString(), StringComparison.Ordinal);
    }

    [SupportedOSPlatform("windows")]
    private static async Task AssertAclAsync()
    {
        var name = "bz-acl-" + Guid.NewGuid().ToString("N")[..12];
        await using var server = ToolSocketServer.TryStartPipe(name, new OutboundQueue(), TextWriter.Null);
        Assert.NotNull(server);

        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(5000, TestContext.Current.CancellationToken);
        var rules = client.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToArray();

        using var me = WindowsIdentity.GetCurrent();
        var network = new SecurityIdentifier(WellKnownSidType.NetworkSid, null);
        var allowed = rules.Where(r => r.AccessControlType == AccessControlType.Allow).Select(r => r.IdentityReference).Distinct().ToArray();
        Assert.Equal([me.User!], allowed);
        Assert.Contains(rules, r => r.AccessControlType == AccessControlType.Deny && r.IdentityReference == network);
    }
}
