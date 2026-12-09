using System.Text.Json;
using Bazaar.Degradation;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Kodo.Modules;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Narrative.Tests;

/// <summary>Doc 76 section 8 and the testing list of section 14: sink loss never fails the caller, the reader hides what the viewer cannot read, append-only, a null sink when off.</summary>
public sealed class NarrativeTests
{
    private static readonly Principal _owner = Principal.User("owner");
    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private static NarrativeEvent Event(string subjectId = "task-1", string subjectKind = "kanban_task", string summary = "line", int minute = 0, string stage = "kanban.transitioned") =>
        new(Guid.NewGuid(), subjectKind, subjectId, stage, summary, new Dictionary<string, string>(), _owner, _t0.AddMinutes(minute), NarrativeLinks.None);

    private static NarrativeOptions On(int queueMax = 100) => new() { Enabled = true, QueueMax = queueMax };

    // ---- sink ----

    [Fact]
    public async Task An_emitted_event_reaches_the_store_in_the_background()
    {
        var store = new InProcessNarrativeStore();
        var sink = new QueuedNarrativeSink(store, On());

        sink.Emit(Event(summary: "moved to Review"));
        await sink.FlushAsync(CancellationToken.None);

        var lines = await Read(store, "kanban_task", "task-1");
        Assert.Equal(["moved to Review"], lines.Select(l => l.Summary).ToArray());
        Assert.Equal(1, sink.Appended);
        Assert.Equal(0, sink.Pending);
    }

    [Fact]
    public async Task A_store_that_fails_never_fails_the_caller_and_the_loss_is_counted()
    {
        var sink = new QueuedNarrativeSink(new FailingStore(), On());

        sink.Emit(Event());
        sink.Emit(Event());
        await sink.FlushAsync(CancellationToken.None);

        Assert.Equal(2, sink.Failed);
        Assert.Equal(0, sink.Appended);
    }

    [Fact]
    public void Emit_never_throws_for_a_null_event()
    {
        var sink = new QueuedNarrativeSink(new InProcessNarrativeStore(), On());

        sink.Emit(null!);

        Assert.Equal(0, sink.Pending);
    }

    [Fact]
    public async Task A_full_queue_drops_the_oldest_counts_them_and_never_blocks_the_caller()
    {
        var gate = new GatedStore();
        var sink = new QueuedNarrativeSink(gate, On(queueMax: 3));

        sink.Emit(Event(summary: "e0"));
        await gate.Started.Task;
        for (var i = 1; i <= 6; i++)
        {
            sink.Emit(Event(summary: "e" + i, minute: i));
        }

        Assert.Equal(3, sink.Pending);
        Assert.Equal(3, sink.Dropped);
        gate.Release.SetResult();
        await sink.FlushAsync(CancellationToken.None);

        Assert.Equal(["e0", "e4", "e5", "e6"], gate.Appended.Select(e => e.Summary).ToArray());
    }

    [Fact]
    public async Task While_disabled_nothing_is_recorded()
    {
        var store = new InProcessNarrativeStore();
        var sink = new QueuedNarrativeSink(store, new NarrativeOptions { Enabled = false });

        sink.Emit(Event());
        await sink.FlushAsync(CancellationToken.None);

        Assert.Empty(await Read(store, "kanban_task", "task-1"));
        Assert.Equal(0, sink.Appended);
    }

    [Fact]
    public async Task Many_threads_can_emit_at_once()
    {
        var store = new InProcessNarrativeStore();
        var sink = new QueuedNarrativeSink(store, On(queueMax: 10_000));

        await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                sink.Emit(Event(subjectId: "t" + t));
            }
        })));
        await sink.FlushAsync(CancellationToken.None);

        Assert.Equal(800, sink.Appended + sink.Dropped);
        Assert.Equal(0, sink.Dropped);
    }

    [Fact]
    public void The_null_sink_drops_every_event_and_never_throws()
    {
        NullNarrativeSink.Instance.Emit(Event());
        NullNarrativeSink.Instance.Emit(null!);

        Assert.Same(NullNarrativeSink.Instance, NullNarrativeSink.Instance);
    }

    // ---- store ----

    [Fact]
    public async Task The_store_keeps_every_line_in_time_order_and_offers_no_way_to_change_one()
    {
        var store = new InProcessNarrativeStore();
        await store.AppendAsync(Event(summary: "second", minute: 5), CancellationToken.None);
        await store.AppendAsync(Event(summary: "first", minute: 1), CancellationToken.None);
        await store.AppendAsync(Event(summary: "correction", minute: 9), CancellationToken.None);
        await store.AppendAsync(Event(subjectId: "other", summary: "elsewhere"), CancellationToken.None);

        var lines = await Read(store, "kanban_task", "task-1");

        Assert.Equal(["first", "second", "correction"], lines.Select(l => l.Summary).ToArray());
        var methods = typeof(INarrativeStore).GetMethods().Select(m => m.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["AppendAsync", "ReadAsync"], methods);
    }

    // ---- reader ----

    [Fact]
    public async Task A_reader_sees_only_the_lines_the_policy_lets_them_read_and_the_rest_are_hidden()
    {
        var store = new InProcessNarrativeStore();
        await store.AppendAsync(Event(summary: "public", stage: "kanban.transitioned"), CancellationToken.None);
        await store.AppendAsync(Event(summary: "private dm", stage: "gc.private", minute: 1), CancellationToken.None);
        var reader = new NarrativeReader(store, new StagePolicy("gc.private"));

        var lines = await ReadAll(reader, "kanban_task", "task-1", Principal.User("dom"));

        Assert.Equal(["public"], lines.Select(l => l.Summary).ToArray());
    }

    [Fact]
    public async Task With_no_policy_or_a_policy_that_throws_nothing_is_shown()
    {
        var store = new InProcessNarrativeStore();
        await store.AppendAsync(Event(), CancellationToken.None);

        Assert.Empty(await ReadAll(new NarrativeReader(store, null), "kanban_task", "task-1", _owner));
        Assert.Empty(await ReadAll(new NarrativeReader(store, new ThrowingPolicy()), "kanban_task", "task-1", _owner));
    }

    [Fact]
    public async Task The_policy_is_asked_about_the_reader_and_the_line()
    {
        var store = new InProcessNarrativeStore();
        var line = Event();
        await store.AppendAsync(line, CancellationToken.None);
        var policy = new RecordingPolicy();

        await ReadAll(new NarrativeReader(store, policy), "kanban_task", "task-1", Principal.Agent("charles"));

        Assert.Equal((Principal.Agent("charles"), line), policy.Asked.Single());
    }

    // ---- summarizers ----

    [Fact]
    public void A_template_summary_fills_the_facts_and_marks_a_missing_one_unknown()
    {
        var summarizer = new TemplateNarrativeSummarizer("reimport.commit", "Re-import committed: {fields_applied} fields applied by {who}.");
        var ctx = new NarrativeContext("kanban_task", "t1", "reimport.commit", new Dictionary<string, string> { ["fields_applied"] = "3" }, _owner, _t0, new NarrativeLinks(ReimportSession: Guid.Empty));

        var evt = summarizer.Summarize(ctx);

        Assert.Equal("Re-import committed: 3 fields applied by unknown.", evt.Summary);
        Assert.Equal("reimport.commit", evt.Stage);
        Assert.Equal(_owner, evt.TriggeredBy);
        Assert.Equal(_t0, evt.OccurredAt);
        Assert.Equal("t1", evt.SubjectId);
        Assert.Equal(Guid.Empty, evt.Links.ReimportSession);
        Assert.Equal(summarizer.Summarize(ctx).Summary, evt.Summary);
    }

    [Fact]
    public void A_fact_cannot_inject_control_characters_or_flood_the_line()
    {
        var summarizer = new TemplateNarrativeSummarizer("s", "Setting {key} was changed.");
        var ctx = new NarrativeContext("setting", "k", "s", new Dictionary<string, string> { ["key"] = "a\nb\u001b[31m" + new string('x', 500) }, _owner, _t0, NarrativeLinks.None);

        var summary = summarizer.Summarize(ctx).Summary;

        Assert.DoesNotContain('\n', summary);
        Assert.DoesNotContain('\u001b', summary);
        Assert.True(summary.Length < 160);
    }

    [Fact]
    public void The_default_templates_cover_the_reimport_kanban_and_setting_stages()
    {
        var stages = NarrativeStages.DefaultSummarizers.Select(s => s.Stage).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(["kanban.transitioned", "reimport.commit", "reimport.conflict.decided", "reimport.diffed", "setting.changed"], stages);
        var decided = NarrativeStages.DefaultSummarizers.Single(s => s.Stage == NarrativeStages.ReimportConflictDecided).Summarize(
            new NarrativeContext("kanban_task", "t", NarrativeStages.ReimportConflictDecided, new Dictionary<string, string> { ["field"] = "due date", ["decided_by"] = "owner", ["choice"] = "kept ours" }, _owner, _t0, NarrativeLinks.None));
        Assert.Equal("Conflict on due date resolved by owner (kept ours).", decided.Summary);
    }

    [Fact]
    public async Task The_emitter_summarizes_and_emits_and_ignores_an_unknown_stage_or_a_failing_summarizer()
    {
        var store = new InProcessNarrativeStore();
        var sink = new QueuedNarrativeSink(store, On());
        var emitter = new NarrativeEmitter(sink, [.. NarrativeStages.DefaultSummarizers, new ThrowingSummarizer()]);
        var facts = new Dictionary<string, string> { ["from"] = "Ready", ["to"] = "In progress" };

        Assert.True(emitter.Emit(new NarrativeContext("kanban_task", "t1", NarrativeStages.KanbanTransitioned, facts, _owner, _t0, NarrativeLinks.None)));
        Assert.False(emitter.Emit(new NarrativeContext("kanban_task", "t1", "no.such.stage", facts, _owner, _t0, NarrativeLinks.None)));
        Assert.False(emitter.Emit(new NarrativeContext("kanban_task", "t1", "boom", facts, _owner, _t0, NarrativeLinks.None)));
        await sink.FlushAsync(CancellationToken.None);

        Assert.Equal(["Moved from Ready to In progress."], (await Read(store, "kanban_task", "t1")).Select(l => l.Summary).ToArray());
    }

    // ---- audit ----

    [Fact]
    public async Task The_three_narrative_audit_events_carry_the_acting_principal()
    {
        var log = new ListLog();
        var trail = new NarrativeAuditTrail(log, new FixedClock(_t0));
        var actor = Principal.User("dom");

        await trail.EnabledAsync(actor, CancellationToken.None);
        await trail.DisabledAsync(actor, CancellationToken.None);
        await trail.RetentionChangedAsync(actor, 0, 30, CancellationToken.None);

        Assert.Equal(["narrative.enabled", "narrative.disabled", "narrative.retention.changed"], log.Entries.Select(e => e.Kind).ToArray());
        Assert.All(log.Entries, e => Assert.Equal("user:dom", e.Actor));
        Assert.All(log.Entries, e => Assert.Equal(_t0, e.Ts));
        using var payload = JsonDocument.Parse(log.Entries[2].Payload);
        Assert.Equal(0, payload.RootElement.GetProperty("old_days").GetInt32());
        Assert.Equal(30, payload.RootElement.GetProperty("new_days").GetInt32());
    }

    // ---- settings, manifest, composition, health ----

    [Fact]
    public void The_manifest_is_optional_and_depends_only_on_audit()
    {
        var manifest = NarrativeComponent.ManifestDefinition;

        Assert.Equal("narrative", manifest.Id);
        Assert.False(manifest.EnabledByDefault);
        Assert.Equal(["audit"], manifest.DependsOn);
        Assert.Equal("narrative", manifest.MigrationNamespace);
        Assert.Equal(NarrativeComponent.MigrationProvider, manifest.MigrationNamespace);
    }

    [Fact]
    public void The_migration_is_embedded_and_creates_the_append_only_table_of_the_doc()
    {
        var assembly = typeof(NarrativeComponent).Assembly;
        var name = Assert.Single(assembly.GetManifestResourceNames(), n => n.EndsWith("narrative.0001_event.sql", StringComparison.Ordinal));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
        var sql = reader.ReadToEnd();

        Assert.Contains("CREATE TABLE narrative_event", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE INDEX narrative_subject ON narrative_event (subject_kind, subject_id, occurred_at)", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("UPDATE", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("DELETE", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void The_settings_default_to_off_and_unlimited()
    {
        Assert.False(NarrativeSettings.Enabled.Default);
        Assert.Equal(0, NarrativeSettings.RetentionDays.Default);
        Assert.Equal(["narrative.enabled", "narrative.queue_max", "narrative.retention_days"], new NarrativeSettingContribution().Settings.Select(d => d.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.False(NarrativeOptions.FromConfiguration(new ConfigurationBuilder().Build()).Enabled);
        Assert.Equal(SettingWriteOutcome.Rejected, Evaluate(NarrativeSettings.RetentionDays, "-1").Outcome);
        Assert.Equal(SettingWriteOutcome.Accepted, Evaluate(NarrativeSettings.RetentionDays, "0").Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, Evaluate(NarrativeSettings.QueueMax, "0").Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, Evaluate(NarrativeSettings.Enabled, "true", SettingRole.Operator).Outcome);
        Assert.Equal(SettingWriteOutcome.Accepted, Evaluate(NarrativeSettings.Enabled, "true", SettingRole.Owner).Outcome);
    }

    private static SettingEvaluation Evaluate(SettingDefinition definition, string json, SettingRole role = SettingRole.Operator)
    {
        using var doc = JsonDocument.Parse(json);
        return definition.Evaluate(new SettingActor(Principal.User("test"), role), doc.RootElement);
    }

    [Fact]
    public async Task The_options_are_read_from_the_bazaar_narrative_section()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Narrative:Enabled"] = "true",
            ["Bazaar:Narrative:QueueMax"] = "0",
            ["Bazaar:Narrative:RetentionDays"] = "30",
        }).Build();

        var options = NarrativeOptions.FromConfiguration(configuration);

        Assert.True(options.Enabled);
        Assert.Equal(1, options.QueueMax);
        Assert.Equal(30, options.RetentionDays);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task The_component_registers_a_sink_that_records_when_enabled_and_a_reader_that_is_closed_without_a_policy()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAuditLog>(new ListLog());
        services.AddSingleton<INarrativeStore, InProcessNarrativeStore>();
        new NarrativeComponent().AddServices(services, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Narrative:Enabled"] = "true" }).Build());
        await using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<INarrativeSink>().Emit(Event(summary: "wired"));
        await provider.GetRequiredService<QueuedNarrativeSink>().FlushAsync(CancellationToken.None);

        Assert.Single(await Read(provider.GetRequiredService<INarrativeStore>(), "kanban_task", "task-1"));
        Assert.Empty(await ReadAll(provider.GetRequiredService<INarrativeReader>(), "kanban_task", "task-1", _owner));
        Assert.True(provider.GetRequiredService<NarrativeEmitter>().Emit(new NarrativeContext("setting", "k", NarrativeStages.SettingChanged, new Dictionary<string, string> { ["key"] = "x.y" }, _owner, _t0, NarrativeLinks.None)));
    }

    [Fact]
    public async Task With_no_database_the_default_store_refuses_reads_nothing_and_reports_the_missing_database()
    {
        var parts = new RecordingParts();
        var services = new ServiceCollection();
        services.AddSingleton<IAuditLog>(new ListLog());
        services.AddSingleton<IDegradedParts>(parts);
        new NarrativeComponent().AddServices(services, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Narrative:Enabled"] = "true" }).Build());
        await using var provider = services.BuildServiceProvider();

        var store = Assert.IsType<UnavailableNarrativeStore>(provider.GetRequiredService<INarrativeStore>());
        await Assert.ThrowsAsync<PartUnavailableException>(async () => await store.AppendAsync(Event(), TestContext.Current.CancellationToken));
        Assert.Empty(await Read(store, "kanban_task", "task-1"));
        Assert.Equal("narrative:event-store", store.Part.Name);
        Assert.Contains("database", Assert.Single(parts.Snapshot()).Reason);
    }

    [Fact]
    public async Task The_health_contract_passes_and_warns_after_loss_and_its_self_test_leaves_no_line_behind()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAuditLog>(new ListLog());
        services.AddSingleton<INarrativeStore>(new FailingStore());
        new NarrativeComponent().AddServices(services, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Narrative:Enabled"] = "true" }).Build());
        await using var provider = services.BuildServiceProvider();
        var health = provider.GetServices<IModuleHealth>().Last(h => h.ModuleId == "narrative");

        Assert.Equal(HealthStatus.Pass, (await health.LivenessAsync(CancellationToken.None)).Status);
        Assert.Equal(HealthStatus.Pass, (await health.ReadinessAsync(CancellationToken.None)).Status);
        Assert.Equal(HealthStatus.Pass, (await health.SelfTestAsync(SelfTestScope.Quick, CancellationToken.None)).Status);

        var sink = provider.GetRequiredService<QueuedNarrativeSink>();
        sink.Emit(Event());
        await sink.FlushAsync(CancellationToken.None);
        var ready = await health.ReadinessAsync(CancellationToken.None);
        Assert.Equal(HealthStatus.Warn, ready.Status);
        Assert.Equal("1", ready.Facts!["failed"]);
        Assert.Contains(health.Dependencies, d => d is { Id: "audit", Kind: DependencyKind.Hard });
    }

    // ---- helpers ----

    private static async Task<List<NarrativeEvent>> Read(INarrativeStore store, string kind, string id)
    {
        var lines = new List<NarrativeEvent>();
        await foreach (var line in store.ReadAsync(kind, id, CancellationToken.None))
        {
            lines.Add(line);
        }

        return lines;
    }

    private static async Task<List<NarrativeEvent>> ReadAll(INarrativeReader reader, string kind, string id, Principal who)
    {
        var lines = new List<NarrativeEvent>();
        await foreach (var line in reader.ReadAsync(kind, id, who, CancellationToken.None))
        {
            lines.Add(line);
        }

        return lines;
    }

    private sealed class FailingStore : INarrativeStore
    {
        public ValueTask AppendAsync(NarrativeEvent evt, CancellationToken ct) => throw new InvalidOperationException("db down");

        public IAsyncEnumerable<NarrativeEvent> ReadAsync(string subjectKind, string subjectId, CancellationToken ct) => throw new InvalidOperationException("db down");
    }

    private sealed class GatedStore : INarrativeStore
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<NarrativeEvent> Appended { get; } = [];

        public async ValueTask AppendAsync(NarrativeEvent evt, CancellationToken ct)
        {
            Started.TrySetResult();
            await Release.Task;
            lock (Appended)
            {
                Appended.Add(evt);
            }
        }

        public IAsyncEnumerable<NarrativeEvent> ReadAsync(string subjectKind, string subjectId, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class StagePolicy(string hiddenStage) : INarrativeAccessPolicy
    {
        public ValueTask<bool> CanReadAsync(Principal reader, NarrativeEvent evt, CancellationToken ct) => ValueTask.FromResult(evt.Stage != hiddenStage);
    }

    private sealed class ThrowingPolicy : INarrativeAccessPolicy
    {
        public ValueTask<bool> CanReadAsync(Principal reader, NarrativeEvent evt, CancellationToken ct) => throw new InvalidOperationException("acl down");
    }

    private sealed class RecordingPolicy : INarrativeAccessPolicy
    {
        public List<(Principal, NarrativeEvent)> Asked { get; } = [];

        public ValueTask<bool> CanReadAsync(Principal reader, NarrativeEvent evt, CancellationToken ct)
        {
            Asked.Add((reader, evt));
            return ValueTask.FromResult(true);
        }
    }

    private sealed class ThrowingSummarizer : INarrativeSummarizer
    {
        public string Stage => "boom";

        public NarrativeEvent Summarize(NarrativeContext ctx) => throw new InvalidOperationException("bad template");
    }

    private sealed class ListLog : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            Entries.Add(e);
            return Task.CompletedTask;
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RecordingParts : IDegradedParts
    {
        private readonly List<DegradedPart> _parts = [];

        public void Report(string moduleId, string part, IReadOnlyList<string> missing) => _parts.Add(new DegradedPart(moduleId, part, missing));

        public IReadOnlyList<DegradedPart> Snapshot() => _parts;
    }
}
