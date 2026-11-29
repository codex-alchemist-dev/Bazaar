using System.Text.Json;
using Bazaar.Contracts.Engines;
using Bazaar.Server.EngineDispatch;
using Bazaar.Server.Luau;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Luau.Tests;

/// <summary>The execute_luau egress rule, registered by the Luau module and read by the dispatcher through the registration.</summary>
public sealed class ExecuteLuauEgressTests
{
    private sealed class AllowingGrants : IEngineGrantReader
    {
        public ValueTask<bool> CoversAsync(Guid agentId, string adapterId, string toolName, RiskClass riskClass, string grantId, CancellationToken ct) =>
            ValueTask.FromResult(true);
    }

    private sealed class CalmTaint : ISessionTaintReader
    {
        public ValueTask<bool> IsHardTaintedAsync(Guid agentId, Guid? sessionId, CancellationToken ct) => ValueTask.FromResult(false);
    }

    private sealed class NullRecorder : IEngineGcRecorder
    {
        public Task RecordAsync(EngineToolCallRecord record, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class NullAudit : IAuditLog
    {
        public Task AppendAsync(AuditEntry e, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static readonly Guid _agent = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>A dispatcher built the way the host builds it: the rules come from the Luau registration, not from a list the test writes.</summary>
    private static EngineToolDispatcher BuildDispatcher(params string[] hosts)
    {
        var services = new ServiceCollection();
        services.AddBazaarLuau();
        using ServiceProvider provider = services.BuildServiceProvider();
        var rules = provider.GetServices<IEngineEgressRule>().ToArray();

        return new EngineToolDispatcher(
            new AllowingGrants(),
            new CalmTaint(),
            new NullRecorder(),
            new NullAudit(),
            new EngineDispatchOptions { RobloxExecOwnerApproval = false, HttpAllowlist = hosts },
            egressRules: rules);
    }

    private static EngineDispatchRequest Req(string args) =>
        new(_agent, "roblox", "g1", "studio-1", "execute_luau", JsonElement.Parse(args));

    [Fact]
    public void Luau_registration_offers_the_execute_luau_rule_only()
    {
        var services = new ServiceCollection();
        services.AddBazaarLuau();
        using ServiceProvider provider = services.BuildServiceProvider();

        var rule = Assert.Single(provider.GetServices<IEngineEgressRule>());
        Assert.IsType<ExecuteLuauEgressRule>(rule);
        Assert.Equal("execute_luau", rule.ToolName);
    }

    [Fact]
    public async Task Execute_luau_with_unlisted_url_is_denied_and_listed_url_is_allowed()
    {
        var d = BuildDispatcher("example.com");
        var bad = JsonSerializer.Serialize(new { code = "game:GetService('HttpService'):GetAsync('https://evil.com/x')" });
        var good = JsonSerializer.Serialize(new { code = "HttpService:GetAsync(\"https://example.com/x\")" });
        var none = JsonSerializer.Serialize(new { code = "print(1)" });

        Assert.Equal(EngineDispatchReason.HostNotAllowlisted, (await d.AuthorizeAsync(Req(bad), TestContext.Current.CancellationToken)).Reason);
        Assert.True((await d.AuthorizeAsync(Req(good), TestContext.Current.CancellationToken)).Allowed);
        Assert.True((await d.AuthorizeAsync(Req(none), TestContext.Current.CancellationToken)).Allowed);
    }

    [Fact]
    public async Task Execute_luau_with_any_url_is_denied_while_the_allowlist_is_empty()
    {
        var d = BuildDispatcher();
        var url = JsonSerializer.Serialize(new { code = "https://example.com/x" });

        Assert.Equal(EngineDispatchReason.HostNotAllowlisted, (await d.AuthorizeAsync(Req(url), TestContext.Current.CancellationToken)).Reason);
    }
}
