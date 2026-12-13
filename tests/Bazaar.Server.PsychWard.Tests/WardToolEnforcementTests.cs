using System.Text.Json.Nodes;
using Bazaar.Contracts.Gc;
using Bazaar.Sanitization;
using Bazaar.Server.CodingPermissions;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.PsychWard.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.PsychWard.Tests;

/// <summary>
/// Doc 26 section 1: "While admitted: pushes, merges and public posts are refused." The real permission gate, the real ward service and
/// the real GC journal run together; only the GC storage, the generic policy table and the trace are in memory.
/// </summary>
public class WardToolEnforcementTests
{
    private static readonly Guid _agentId = GcWardJournalTests._agent.Id;
    private static readonly string _agent = _agentId.ToString("D");

    private sealed class PassThroughSanitizer : ITextSanitizer
    {
        public SanitizedText Sanitize(string text, SensitiveTerms terms) => new(text, []);
    }

    private static (ServiceProvider Sp, GcWardJournalTests.FakeWriter Log, FakeTimeProvider Time) Host()
    {
        var time = new FakeTimeProvider();
        var log = new GcWardJournalTests.FakeWriter();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton<ITextSanitizer, PassThroughSanitizer>();
        services.AddSingleton<IGcProvisioner>(new GcWardJournalTests.FakeProvisioner());
        services.AddSingleton<IGcLogWriter>(log);
        services.AddSingleton<IWardPrincipalDirectory, GcWardJournalTests.FakeDirectory>();
        services.AddSingleton<IGenericToolPolicy>(FakeGenericToolPolicy.AllowAll());
        services.AddSingleton<IToolCallTrace>(new InMemoryToolCallTrace(time));
        services.AddSingleton<IAgentFreeze>(new InMemoryAgentFreeze());
        services.AddInMemoryWardStores();
        services.AddBazaarPsychWard();
        services.AddBazaarCodingPermissions();
        return (services.BuildServiceProvider(), log, time);
    }

    private static ToolCallContext Call(string agent, string tool, ToolCapabilityClass cls, string? branch = null) =>
        new(agent, "session-1", tool, cls, new string('a', 64), "agent", SessionTaint.None, TargetBranch: branch);

    private static string Action(AppendRequest r) => JsonNode.Parse(r.PayloadJson!)!["action"]!.GetValue<string>();

    [Theory]
    [InlineData("git.push", ToolCapabilityClass.Push, "push", "agent/fix-x")]
    [InlineData("git.merge", ToolCapabilityClass.Merge, "merge", null)]
    [InlineData("forum.post", ToolCapabilityClass.Post, "post", null)]
    public async Task A_warded_agent_is_refused_with_a_typed_denial_and_a_visible_ward_gc_line(string tool, ToolCapabilityClass cls, string capability, string? branch)
    {
        var (sp, log, _) = Host();
        using var _ = sp;
        await sp.GetRequiredService<IPsychWardService>().AdmitAsync(_agentId, WardTrigger.OwnerReferral, "test", CancellationToken.None);

        var decision = await sp.GetRequiredService<IToolPermissionGate>().EvaluateAsync(Call(_agent, tool, cls, branch), CancellationToken.None);

        Assert.Equal(PermissionOutcome.Deny, decision.Outcome);
        Assert.Equal(PermissionDenialCodes.PsychWard, decision.Code);
        Assert.Contains("Psych Ward", decision.Reason);
        var refusal = Assert.Single(log.Appended, a => Action(a) == "ward_refused");
        var payload = JsonNode.Parse(refusal.PayloadJson!)!;
        Assert.Equal(capability, payload["capability"]!.GetValue<string>());
        Assert.Equal(tool, payload["tool"]!.GetValue<string>());
        Assert.Contains("Psych Ward", payload["text"]!.GetValue<string>());
        Assert.Equal(GcEventKinds.System, refusal.Kind);
        Assert.Equal(GcWardJournal.WardGcId(Guid.Parse(payload["stay_id"]!.GetValue<string>())), refusal.GcId);
    }

    [Fact]
    public async Task Reads_and_execs_are_not_restricted_and_other_agents_are_untouched()
    {
        var (sp, log, _) = Host();
        using var _ = sp;
        await sp.GetRequiredService<IPsychWardService>().AdmitAsync(_agentId, WardTrigger.OwnerReferral, null, CancellationToken.None);
        var gate = sp.GetRequiredService<IToolPermissionGate>();

        Assert.Equal(PermissionOutcome.Allow, (await gate.EvaluateAsync(Call(_agent, "fs.read", ToolCapabilityClass.Read), CancellationToken.None)).Outcome);
        var other = await gate.EvaluateAsync(Call(Guid.NewGuid().ToString("D"), "forum.post", ToolCapabilityClass.Post), CancellationToken.None);

        Assert.Equal(PermissionOutcome.Allow, other.Outcome);
        Assert.DoesNotContain(log.Appended, a => Action(a) == "ward_refused");
    }

    [Fact]
    public async Task Discharge_restores_the_tools()
    {
        var (sp, _, time) = Host();
        using var _ = sp;
        var ward = sp.GetRequiredService<IPsychWardService>();
        var gate = sp.GetRequiredService<IToolPermissionGate>();
        await ward.AdmitAsync(_agentId, WardTrigger.OwnerReferral, null, CancellationToken.None);
        Assert.Equal(PermissionOutcome.Deny, (await gate.EvaluateAsync(Call(_agent, "forum.post", ToolCapabilityClass.Post), CancellationToken.None)).Outcome);

        time.Advance(TimeSpan.FromMinutes(61));
        Assert.True((await ward.DischargeAsync(_agentId, new DischargeRequest(true), CancellationToken.None)).Accepted);

        var post = await gate.EvaluateAsync(Call(_agent, "forum.post", ToolCapabilityClass.Post), CancellationToken.None);
        Assert.Equal(PermissionOutcome.Allow, post.Outcome);
        Assert.Null(post.Code);

        // A merge is back to its ordinary rule (an approval per action), not a ward denial.
        var merge = await gate.EvaluateAsync(Call(_agent, "git.merge", ToolCapabilityClass.Merge), CancellationToken.None);
        Assert.Equal(PermissionOutcome.RequireApproval, merge.Outcome);
    }

    [Fact]
    public async Task A_burst_of_refusals_writes_one_gc_line_per_capability_per_minute()
    {
        var (sp, log, time) = Host();
        using var _ = sp;
        await sp.GetRequiredService<IPsychWardService>().AdmitAsync(_agentId, WardTrigger.OwnerReferral, null, CancellationToken.None);
        var gate = sp.GetRequiredService<IToolPermissionGate>();

        for (var i = 0; i < 5; i++)
        {
            await gate.EvaluateAsync(Call(_agent, "forum.post", ToolCapabilityClass.Post), CancellationToken.None);
        }

        Assert.Single(log.Appended, a => Action(a) == "ward_refused");
        time.Advance(TimeSpan.FromMinutes(2));
        await gate.EvaluateAsync(Call(_agent, "forum.post", ToolCapabilityClass.Post), CancellationToken.None);
        Assert.Equal(2, log.Appended.Count(a => Action(a) == "ward_refused"));
    }

    [Fact]
    public async Task A_failing_ward_store_denies_the_call()
    {
        var time = new FakeTimeProvider();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton<ITextSanitizer, PassThroughSanitizer>();
        services.AddSingleton<IGenericToolPolicy>(FakeGenericToolPolicy.AllowAll());
        services.AddSingleton<IToolCallTrace>(new InMemoryToolCallTrace(time));
        services.AddSingleton<IAgentFreeze>(new InMemoryAgentFreeze());
        services.AddBazaarPsychWard(); // stores stay unbound
        services.AddBazaarCodingPermissions();
        using var sp = services.BuildServiceProvider();

        var decision = await sp.GetRequiredService<IToolPermissionGate>().EvaluateAsync(Call(_agent, "forum.post", ToolCapabilityClass.Post), CancellationToken.None);

        Assert.Equal(PermissionOutcome.Deny, decision.Outcome);
    }
}
