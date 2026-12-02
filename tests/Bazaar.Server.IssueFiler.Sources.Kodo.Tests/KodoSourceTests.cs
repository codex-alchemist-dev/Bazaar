using Bazaar.Server.IssueFiler.Sources.Kodo;
using Bazaar.Server.Kodo;
using Cdax.Kodo.Contracts;
using Cdax.Telemetry.Redaction;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler.Sources.Kodo.Tests;

public class KodoSourceTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly SignalScope _scope = new("install", "self");

    private static KodoStatusSnapshotDto Snapshot(params KodoComponentDto[] components) =>
        new(1, 1, new KodoStatusDto("failing", null, 40, _now, []), null, components);

    private static KodoComponentDto C(string id, string state, int minutesAgo) => new(id, state, state == "green" ? null : "cause_x", _now.AddMinutes(-minutesAgo));

    [Fact]
    public void Only_red_components_open_long_enough_file_and_amber_never_does()
    {
        var snap = Snapshot(C("host.disk.free", "red", 45), C("host.cpu", "red", 5), C("host.mem", "amber", 300), C("host.net", "green", 999), C("module.vault.readiness", "red", 60));

        var incidents = KodoIssues.Signals(snap, KodoIssues.IncidentKind, TimeSpan.FromMinutes(30), _now, _scope).ToList();
        var silent = KodoIssues.Signals(snap, KodoIssues.SilentKind, TimeSpan.FromMinutes(30), _now, _scope).ToList();

        var incident = Assert.Single(incidents);
        Assert.Equal("kodo:host.disk.free:self", incident.Fingerprint);
        Assert.Equal(_now.AddMinutes(-45), incident.ObservedAt);
        var module = Assert.Single(silent);
        Assert.Equal("module.silent:vault", module.Fingerprint);
        Assert.Equal("readiness", module.Facts["check"]);
    }

    [Fact]
    public async Task The_source_is_off_by_default_hands_out_each_episode_once_and_needs_kodo_enabled()
    {
        var snap = Snapshot(C("host.disk.free", "red", 45));
        var ct = TestContext.Current.CancellationToken;
        var off = new KodoIssueSource(KodoIssues.IncidentKind, new Status(snap), Options.Create(new IssueFilerOptions()), new Clock());
        var on = new KodoIssueSource(KodoIssues.IncidentKind, new Status(snap), Options.Create(new IssueFilerOptions { KodoSourceEnabled = true }), new Clock());
        var kodoOff = new KodoIssueSource(KodoIssues.IncidentKind, new Status(snap, enabled: false), Options.Create(new IssueFilerOptions { KodoSourceEnabled = true }), new Clock());

        Assert.Empty(await Drain(off, ct));
        Assert.Empty(await Drain(kodoOff, ct));
        Assert.Single(await Drain(on, ct));
        Assert.Empty(await Drain(on, ct));
    }

    [Fact]
    public void Both_templates_render_a_marker_first_body_with_no_free_text_that_passes_the_gate()
    {
        var gate = new IssueRedactionGate(new Redactor());
        var snap = Snapshot(C("host.disk.free", "red", 45), C("module.vault.liveness", "red", 60));
        var summary = new GroupSummary(2, _now.AddHours(-3), _now, null, null);

        foreach (var (kind, template) in new (string, IIssueTemplate)[] { (KodoIssues.IncidentKind, new KodoIncidentTemplate()), (KodoIssues.SilentKind, new ModuleSilentTemplate()) })
        {
            var signal = KodoIssues.Signals(snap, kind, TimeSpan.Zero, _now, _scope).Single();
            var gated = gate.Apply(signal, template.DeclaredFactKeys);
            var issue = template.Render(gated.Signal!, summary, "Bazaar");

            Assert.True(gated.Passed);
            Assert.Equal(0, gated.FactsDropped);
            Assert.StartsWith("<!-- bazaar-issue-fp: ", issue.Body, StringComparison.Ordinal);
            Assert.True(issue.Title.Length <= IssueTemplateText.MaxTitleLength);
            Assert.True(gate.CheckRendered(issue).Passed);
        }

        var silent = KodoIssues.Signals(snap, KodoIssues.SilentKind, TimeSpan.Zero, _now, _scope).Single();
        Assert.Equal("Module not responding: vault", new ModuleSilentTemplate().Render(silent, summary, "Bazaar").Title);
    }

    private static async Task<List<IssueSignal>> Drain(KodoIssueSource source, CancellationToken ct)
    {
        var list = new List<IssueSignal>();
        await foreach (var s in source.PollAsync(_now, ct))
        {
            list.Add(s);
        }

        return list;
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class Status(KodoStatusSnapshotDto snapshot, bool enabled = true) : IKodoStatusSource
    {
        public bool Enabled => enabled;

        public KodoStatusSnapshotDto? Latest => snapshot;

        public IReadOnlyList<KodoJournalEntryView> RecentJournal(int limit) => [];

        public KodoJournalProofView? JournalProof(long sequence) => null;
    }
}
