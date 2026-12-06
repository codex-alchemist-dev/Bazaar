using System.Reflection;
using Cdax.Core;
using static Bazaar.Server.Reimport.Tests.Harness;

namespace Bazaar.Server.Reimport.Tests;

/// <summary>
/// The GC target (doc 76 section 11, section 14 "GC append-only"). The fake log is append-only by construction: its only mutation is Add,
/// so any code path that edited or removed a row would have to go through a method the port does not have.
/// </summary>
public sealed class GcAppendOnlyTargetTests
{
    private sealed record Row(int Seq, string MessageId, string Kind, string Body);

    private sealed class FakeGcLog : IGcImportedMessageReader, IGcAppendOnlyWriter
    {
        private readonly List<Row> _rows = [];
        public Dictionary<string, (bool ImportOrigin, bool Edited, bool Tombstoned)> Flags { get; } = [];

        public List<Row> Rows => _rows;

        public void Seed(string id, string body, bool importOrigin = true, bool edited = false, bool tombstoned = false)
        {
            _rows.Add(new Row(_rows.Count, id, "message", body));
            Flags[id] = (importOrigin, edited, tombstoned);
        }

        public ValueTask<GcMessageState?> ReadAsync(string messageId, CancellationToken ct)
        {
            if (!Flags.TryGetValue(messageId, out var f))
            {
                return ValueTask.FromResult<GcMessageState?>(null);
            }

            var body = _rows.Last(r => r.MessageId == messageId && r.Kind != "note").Body;
            return ValueTask.FromResult<GcMessageState?>(new GcMessageState(body, f.ImportOrigin, f.Edited, f.Tombstoned));
        }

        public ValueTask<string> AppendEditedVersionAsync(string messageId, string newBody, Principal actor, ReimportAttribution a, CancellationToken ct) =>
            Add(messageId, "version", newBody);

        public ValueTask<string> AppendImportMessageAsync(string messageId, string body, Principal actor, ReimportAttribution a, CancellationToken ct) =>
            Add(messageId, "import", body);

        public ValueTask<string> AppendSystemNoteAsync(string messageId, string note, Principal actor, ReimportAttribution a, CancellationToken ct) =>
            Add(messageId, "note", note);

        private ValueTask<string> Add(string id, string kind, string body)
        {
            _rows.Add(new Row(_rows.Count, id, kind, body));
            return ValueTask.FromResult("seq-" + (_rows.Count - 1));
        }
    }

    private static readonly ReimportAttribution _attribution = new(Guid.NewGuid());

    [Fact]
    public void The_writer_port_has_only_append_operations()
    {
        var names = typeof(IGcAppendOnlyWriter).GetMethods().Select(m => m.Name).ToList();
        Assert.All(names, n => Assert.StartsWith("Append", n, StringComparison.Ordinal));
        var banned = new[] { "Update", "Delete", "Remove", "Replace", "Overwrite", "Purge", "Set", "Edit" };
        Assert.DoesNotContain(names, n => banned.Any(b => n.Contains(b, StringComparison.Ordinal) && !n.StartsWith("AppendEditedVersion", StringComparison.Ordinal)));
        Assert.DoesNotContain(typeof(IGcImportedMessageReader).GetMethods(), m => !m.Name.StartsWith("Read", StringComparison.Ordinal));
    }

    [Fact]
    public void The_target_is_append_only_and_offers_no_overwrite_or_manual_value()
    {
        var target = new GcAppendOnlyTarget(new FakeGcLog(), new FakeGcLog());
        Assert.Equal(TargetWriteMode.AppendOnly, target.Mode);
        Assert.Contains(ConflictChoice.KeepOurs, target.ConflictChoices);
        Assert.Contains(ConflictChoice.TakeTheirs, target.ConflictChoices);
        Assert.DoesNotContain(ConflictChoice.ManualValue, target.ConflictChoices);
    }

    [Fact]
    public void The_target_type_holds_no_reference_to_anything_but_the_two_ports()
    {
        var ctor = Assert.Single(typeof(GcAppendOnlyTarget).GetConstructors());
        Assert.Equal([typeof(IGcImportedMessageReader), typeof(IGcAppendOnlyWriter)], ctor.GetParameters().Select(p => p.ParameterType));
        var fieldTypes = typeof(GcAppendOnlyTarget).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Select(f => f.FieldType);
        Assert.All(fieldTypes, t => Assert.Contains(t, new[] { typeof(IGcImportedMessageReader), typeof(IGcAppendOnlyWriter), typeof(IReadOnlySet<ConflictChoice>), typeof(HashSet<ConflictChoice>) }));
    }

    [Fact]
    public async Task An_unedited_import_origin_message_gets_a_new_edited_version_and_keeps_its_old_body()
    {
        var log = new FakeGcLog();
        log.Seed("m1", "old");
        var result = await new GcAppendOnlyTarget(log, log).ApplyAsync("m1", F(("body", "new")), Alice, _attribution, TestContext.Current.CancellationToken);
        Assert.True(result.Ok);
        Assert.Equal(["message:old", "version:new"], log.Rows.Select(r => r.Kind + ":" + r.Body));
    }

    [Fact]
    public async Task An_edited_message_is_never_touched_the_incoming_body_is_appended_beside_a_note()
    {
        var log = new FakeGcLog();
        log.Seed("m1", "human edit", edited: true);
        var before = log.Rows.ToList();
        var result = await new GcAppendOnlyTarget(log, log).ApplyAsync("m1", F(("body", "theirs")), Alice, _attribution, TestContext.Current.CancellationToken);
        Assert.True(result.Ok);
        Assert.Equal(before, log.Rows.Take(before.Count));
        Assert.Equal(["import", "note"], log.Rows.Skip(before.Count).Select(r => r.Kind));
    }

    [Theory]
    [InlineData(false, false)] // not import-origin: a human or agent message is never a target
    [InlineData(true, true)] // erasure tombstone: never restored by a re-import
    public async Task Messages_that_are_not_import_origin_or_are_tombstoned_are_never_written(bool importOrigin, bool tombstoned)
    {
        var log = new FakeGcLog();
        log.Seed("m1", "body", importOrigin: importOrigin, tombstoned: tombstoned);
        var target = new GcAppendOnlyTarget(log, log);
        Assert.False(await target.IsWritableAsync("m1", TestContext.Current.CancellationToken));
        var result = await target.ApplyAsync("m1", F(("body", "x")), Alice, _attribution, TestContext.Current.CancellationToken);
        Assert.False(result.Ok);
        Assert.Single(log.Rows);
    }

    [Fact]
    public async Task A_missing_message_and_unsupported_or_null_fields_are_refused()
    {
        var log = new FakeGcLog();
        log.Seed("m1", "body");
        var target = new GcAppendOnlyTarget(log, log);
        Assert.False((await target.ApplyAsync("nope", F(("body", "x")), Alice, _attribution, TestContext.Current.CancellationToken)).Ok);
        Assert.False((await target.ApplyAsync("m1", F(("author", "x")), Alice, _attribution, TestContext.Current.CancellationToken)).Ok);
        Assert.False((await target.ApplyAsync("m1", F(("body", null)), Alice, _attribution, TestContext.Current.CancellationToken)).Ok);
        Assert.Single(log.Rows);
    }

    [Fact]
    public async Task A_conflict_on_a_gc_message_offers_no_overwrite_through_the_service()
    {
        var log = new FakeGcLog();
        log.Seed("m1", "ours-edit", edited: true);
        var env = new Env();
        var target = new GcAppendOnlyTarget(log, log);
        await env.Snapshots.PutAsync(new ReimportSnapshot(Guid.NewGuid(), env.TokenId, "import-job", "j1", Start, Owner, null,
            [new SnapshotItem("gc_message", "m1", "v1", F(("body", "imported")))]), TestContext.Current.CancellationToken);
        env.Build(extraTargets: target);

        var s = await env.Service.SubmitAsync(
            new ReimportSubmission(Alice, env.Token, "h", [new ReimportRecord("gc_message", "m1", F(("body", "source-edit")))]), TestContext.Current.CancellationToken);
        var conflict = Assert.Single(s.Conflicts);

        var manual = await env.Service.DecideAsync(conflict.ConflictId, new ConflictDecision(ConflictChoice.ManualValue, "typed"), Owner, null, TestContext.Current.CancellationToken);
        Assert.Equal(ConflictDecisionOutcome.ChoiceNotOffered, manual.Outcome);
        Assert.Single(log.Rows);

        var theirs = await env.Service.DecideAsync(conflict.ConflictId, new ConflictDecision(ConflictChoice.TakeTheirs), Owner, null, TestContext.Current.CancellationToken);
        Assert.Equal(ConflictDecisionOutcome.Applied, theirs.Outcome);
        Assert.Equal("message:ours-edit", log.Rows[0].Kind + ":" + log.Rows[0].Body);
        Assert.Equal(["import", "note"], log.Rows.Skip(1).Select(r => r.Kind));
    }

    /// <summary>
    /// Property test: for many random histories and random re-import attempts, no existing row is ever changed or removed, rows only
    /// grow, and a message that is tombstoned or not import-origin never gains a row.
    /// </summary>
    [Fact]
    public async Task Property_no_reimport_path_edits_or_deletes_a_gc_row()
    {
        var rng = new Random(7612);
        for (var round = 0; round < 300; round++)
        {
            var log = new FakeGcLog();
            var ids = Enumerable.Range(0, 4).Select(i => "m" + i).ToArray();
            foreach (var id in ids)
            {
                log.Seed(id, "body-" + id + rng.Next(5), importOrigin: rng.Next(3) != 0, edited: rng.Next(2) == 0, tombstoned: rng.Next(4) == 0);
            }

            var target = new GcAppendOnlyTarget(log, log);
            for (var step = 0; step < 12; step++)
            {
                var snapshot = log.Rows.ToList();
                var id = ids[rng.Next(ids.Length)];
                var flags = log.Flags[id];
                var fields = rng.Next(6) switch
                {
                    0 => F(("body", null)),
                    1 => F(("other", "x")),
                    _ => F(("body", "in-" + rng.Next(10))),
                };

                var result = await target.ApplyAsync(id, fields, Alice, _attribution, TestContext.Current.CancellationToken);

                Assert.True(log.Rows.Count >= snapshot.Count);
                Assert.Equal(snapshot, log.Rows.Take(snapshot.Count)); // every earlier row is identical: nothing edited, nothing removed
                var added = log.Rows.Count - snapshot.Count;
                if (!result.Ok)
                {
                    Assert.Equal(0, added);
                }

                if (flags.Tombstoned || !flags.ImportOrigin)
                {
                    Assert.Equal(0, added);
                }
            }
        }
    }
}
