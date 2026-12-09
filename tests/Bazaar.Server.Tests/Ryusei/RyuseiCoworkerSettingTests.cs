using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.RyuseiFuda.Orrery;
using Bazaar.RyuseiFuda.Postgres;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Settings;
using Bazaar.Server.Tests.Settings;
using Cdax.Core;
using Cdax.Settings;
using Npgsql;

namespace Bazaar.Server.Tests.Ryusei;

/// <summary>
/// <c>ryusei.coworker_triggers</c> (doc 38, Settings; a project key) is read by the schedule tool on each request. A coworker
/// target is refused with the setting's reason when the setting is <c>off</c>, so the refusal happens before the database is reached.
/// </summary>
public sealed class RyuseiCoworkerSettingTests
{
    private static readonly SettingActor _owner = new(Principal.User("owner-dom"), SettingRole.Owner);
    private static readonly Guid _project = Guid.Parse("11111111-1111-7111-8111-111111111111");
    private static readonly Guid _agent = Guid.Parse("aaaaaaaa-aaaa-7aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid _coworker = Guid.Parse("bbbbbbbb-bbbb-7bbb-8bbb-bbbbbbbbbbbb");
    private static readonly Guid _session = Guid.Parse("33333333-3333-7333-8333-333333333333");
    private static readonly Guid _turn = Guid.Parse("44444444-4444-7444-8444-444444444444");

    private static string CoworkerScheduleJson => $$"""
        {
          "kind": "interval",
          "purpose": "check the build",
          "targets": ["{{_coworker:D}}"],
          "spec": {"every": "PT30M", "anchor": "2026-11-08T12:00:00Z"}
        }
        """;

    /// <summary>Both agents are active members of <see cref="_project"/>.</summary>
    private sealed class TwoAgentDirectory : IRyuseiAgentDirectory
    {
        public Task<RyuseiAgentLookup> ResolveAsync(Guid callerAgentId, IReadOnlyCollection<Guid> targetAgentIds, CancellationToken ct)
        {
            RyuseiActor? caller = RyuseiActor.ForAgent(callerAgentId, _project);
            var targets = targetAgentIds
                .Distinct()
                .Select(id => new RyuseiTargetInfo(id, _project, true))
                .ToList();
            return Task.FromResult(new RyuseiAgentLookup(caller, targets));
        }
    }

    /// <summary>Never reached by the refusal path; it points at a closed port so a call would fail loudly.</summary>
    private static RyuseiTriggerService Service(CapturingAuditLog audit) =>
        RyuseiFudaPostgresFactory.CreateTriggerService(NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=1"), Bazaar.Server.Tests.Souls.SoulDb.Shared, audit);

    private static async Task<JsonNode> RunAsync(RyuseiScheduleTool tool, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var raw = await tool.ExecuteAsync(
            doc.RootElement.Clone(),
            new ToolCallContext(_agent, _session, _turn, 0),
            TestContext.Current.CancellationToken);
        return JsonNode.Parse(raw)!;
    }

    [Fact]
    public async Task A_coworker_target_is_refused_when_the_project_setting_is_off()
    {
        var sink = new InMemorySettingAuditSink();
        var store = new InMemorySettingStore(new SettingRegistry(RyuseiSettings.All, BazaarSettingScopes.Catalogue), sink);
        await store.SetAsync(RyuseiSettings.CoworkerTriggers, RyuseiCoworkerTriggers.Off, _owner, _project.ToString(), TestContext.Current.CancellationToken);
        var tool = new RyuseiScheduleTool(Service(new CapturingAuditLog()), new TwoAgentDirectory(), TimeProvider.System, settings: store);

        var result = await RunAsync(tool, CoworkerScheduleJson);

        Assert.Equal("refused", result["status"]!.GetValue<string>());
        Assert.Equal("CoworkerTriggersOff", result["refusal"]!.GetValue<string>());
    }
}
