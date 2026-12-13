using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;
using Npgsql;

namespace Bazaar.InstallProof;

/// <summary>
/// The team-loop proof (docs/design/34, "Fresh-install proof", team loop): on a managed install made by scripts/install/install-linux.sh with the team step on, the planner
/// opens a chat for the work, the owner's card is made and handed over in it, the engineer reads the approved skill, codes and moves the card to Review, the reviewer is asked
/// in the chat (and asked again when the first ask goes unanswered), reviews and the card reaches Done. Every hand-off is a chat message: the proof reads the chat back over
/// the wire (what a client shows) and fails when a ping, a message or an attachment is missing. Agents decide nothing by themselves here: the model is the scripted stub, so each
/// turn makes the calls the script holds; what is real is the host, the wake, the tool, the pass and the message path.
/// </summary>
public sealed class Team(Options o)
{
    private const string _objectivePath = "roadmap/objectives/fix-add.md";
    private const string _skill = "fix-add-notes";
    private const string _fix = "*** Begin Patch\n*** Update File: src/add.sh\n@@\n # add two integers\n-echo $(($1 - $2))\n+echo $(($1 + $2))\n*** End Patch";

    private readonly Guid _engineer = Guid.Parse(o.Require("engineer"));
    private readonly Guid _architect = Guid.Parse(o.Require("architect"));
    private readonly Guid _reviewer = Guid.Parse(o.Require("reviewer"));
    private readonly string _repo = o.Require("repo");
    private readonly TimeSpan _timeout = TimeSpan.FromSeconds(o.GetInt("timeout-seconds", 600));
    private readonly string _runId = Guid.NewGuid().ToString("N")[..6];
    private readonly List<string> _failures = [];
    private string _cardTitle => "Fix add in the sample repo " + _runId;
    private string _roomTitle => "Fix add room " + _runId;
    private NpgsqlDataSource _db = null!;
    private StubModelServer _model = null!;
    private WireClient _client = null!;

    public async Task<int> RunAsync()
    {
        var ct = CancellationToken.None;
        _db = NpgsqlDataSource.Create(o.Require("db"));
        await using var model = await StubModelServer.StartAsync(o.GetInt("model-port", 7391));
        _model = model;
        var projectId = ReadCompanyProject(o.Require("intake"));
        var owner = await OwnerDevice.EnsureAsync(_db, Path.Combine(o.Require("out"), "owner-device.key"), ct);
        _client = new WireClient(
            new WebSocketWireTransportFactory(new Uri(o.Require("ws"))), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "install-proof-team", DeviceClass = "headless", ClientBuild = "0.0.0-proof", Credential = o.Require("token") },
            TimeProvider.System);
        using var cts = new CancellationTokenSource(_timeout);
        var run = _client.RunAsync(cts.Token);
        try
        {
            await SeedTeamAsync(ct);
            await _client.SubscribeAsync(WireStreams.GcPrefix + Seed.ProofGc.ToString("D"), cts.Token);
            using var http = new HttpClient { BaseAddress = new Uri(o.Require("base")) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", o.Require("token"));

            // Skills: the owner registers, reviews and approves (device-signed) the skill folder that is in the Vault, then grants it to the engineer.
            var digest = await ApproveSkillAsync(http, owner, ct);
            Check(digest is not null, "skill approved by the owner's device");

            var nonce = Guid.NewGuid().ToString("N")[..8];
            string plan = "plan-" + nonce, open = "open-" + nonce, make = "make-" + nonce, hand = "hand-" + nonce, eng = "eng-" + nonce;

            // 1. The owner asks the planner (in the proof room) for the work. The planner opens a chat with the engineer and the reviewer.
            _model.AddScript(open, "Got it. I will wait for the card to land in this room.");
            _model.AddScript(plan, "The room is open, the card comes next.");
            _model.QueueToolCall(
                "gc.start",
                $$"""{"title":"{{_roomTitle}}","message":"New work: the add script subtracts. Cards go here. {{open}}","memberAgentIds":["{{_engineer:D}}","{{_reviewer:D}}"],"objective":"{{_objectivePath}}"}""",
                plan);
            await SendAsync(Seed.ProofGc, "Please get the team on the add fix, " + plan, [_architect], cts.Token);
            var room = await WaitGuidAsync("SELECT gc_id::text FROM gc WHERE title = '" + _roomTitle + "' AND type_key = 'project'", 60, ct);
            Check(room != default, "planner started the chat (gc.start)");
            if (room == default)
            {
                return await FinishAsync(room, Guid.Empty, ct);
            }

            await _client.SubscribeAsync(WireStreams.GcPrefix + room.ToString("D"), cts.Token);
            Check(await WaitAsync(async () => (await ColumnAsync("SELECT principal_id::text FROM gc_member WHERE gc_id = $1", room, ct)).Count == 4, 20, ct), "chat has the owner, planner, engineer and reviewer");
            var openSeq = await WaitSeqAsync(room, _architect, 1, 30, ct);
            Check(openSeq > 0, "planner's opening message is in the chat");
            var openMentions = (await ColumnAsync("SELECT target_principal_id::text FROM gc_mention WHERE gc_id = $1 AND seq = " + openSeq, room, ct)).Order(StringComparer.Ordinal).ToList();
            Check(openMentions.SequenceEqual(new[] { _engineer, _reviewer }.Select(g => g.ToString("D")).Order(StringComparer.Ordinal)), "opening message pings the engineer and the reviewer");
            Check(await WaitAsync(async () => (await ColumnAsync("SELECT ref_kind || ':' || ref_id FROM entry_ref WHERE gc_id = $1 AND seq = " + openSeq, room, ct)).Contains("vault_doc:" + _objectivePath), 20, ct), "opening message has the objective attached");
            Check(await WaitSeqAsync(room, _engineer, openSeq + 1, 90, ct) > 0, "engineer answers the opening ping in the chat");
            Check(await WaitSeqAsync(room, _reviewer, openSeq + 1, 90, ct) > 0, "reviewer answers the opening ping in the chat");

            // 2. The planner makes the card in the chat.
            _model.AddScript(make, "Card made. I will hand it over next.");
            _model.QueueToolCall("kanban.create_task", $$"""{"title":"{{_cardTitle}}","objective":"{{_objectivePath}}"}""", make);
            await SendAsync(room, "Make a card for the add fix. " + make, [_architect], cts.Token);
            var card = await WaitGuidAsync("SELECT id::text FROM tasks WHERE title = '" + _cardTitle + "'", 60, ct);
            Check(card != default, "planner made the card (kanban.create_task)");
            if (card == default)
            {
                return await FinishAsync(room, card, ct);
            }

            // 3. The engineer's work, queued under the hand-off note's marker. Versions are read when the model asks (the card's version moves with each step).
            _model.AddScript(eng, "I have the card, I read the skill and I am on it.");
            _model.QueueToolCall("skills.load", $$"""{"name":"{{_skill}}"}""", eng);
            _model.QueueToolCallWithArguments("kanban.transition", _ => Json(new { taskId = card, to = "in_progress", expectedVersion = VersionOf(card), reason = "Taking the card." }), eng);
            _model.QueueToolCall("read", """{"path":"src/add.sh"}""", eng);
            _model.QueueToolCall("search", """{"pattern":"add","literal":true}""", eng);
            _model.QueueToolCall("patch", JsonSerializer.Serialize(new Dictionary<string, string> { ["patch_text"] = _fix }), eng);
            _model.QueueToolCall("run_checks", "{}", eng);
            _model.QueueToolCall("git_commit", """{"subject":"Fix add so it adds"}""", eng);
            _model.QueueToolCall("run_checks", "{}", eng);
            _model.QueueToolCallWithArguments("kanban.transition", _ => Json(new { taskId = card, to = "review", expectedVersion = VersionOf(card), reason = "The fix is committed and the checks pass." }), eng);

            // The reviewer is asked by the peer-review pass: the first ask gets a short answer and no review (so the card stays in Review at the same version), the reminder
            // gets the review. The review tool reads the commit the card links; its own session is scripted by the pull request line.
            var baseCommit = (await GitAsync(["rev-parse", "main"], ct)).Trim();
            var ask = $"review requested for card \"{_cardTitle}\"";
            var again = $"still waiting for your review of card \"{_cardTitle}\"";
            _model.AddScript(ask, "I have seen the request and will look at it in a moment.");
            // The review prompt holds the chat tail (which has the two requests above) and then the diff; the stub takes the marker that occurs last, so this one is a line of the diff.
            _model.AddScript("+echo $(($1 + $2))", "The fix changes subtraction to addition, the card asks for exactly that and the server check run passed.\nVERDICT: APPROVE");
            _model.QueueToolCallWithArguments("review", _ =>
            {
                using var cmd = _db.CreateCommand("SELECT ref FROM task_links WHERE task_id = $1 AND kind = 'commit' ORDER BY 1 LIMIT 1");
                cmd.Parameters.AddWithValue(card);
                var head = cmd.ExecuteScalar() as string ?? throw new InvalidOperationException("The card has no commit link yet.");
                return Json(new { repository = "acme/sample", number = 1, base_commit = baseCommit, head_commit = head });
            }, again);
            _model.QueueToolCallWithArguments("kanban.transition", _ => Json(new { taskId = card, to = "done", expectedVersion = VersionOf(card), reason = "Reviewed and approved in the chat." }), again);
            _model.AddScript(again, "Approved. The fix is right and the checks pass, so I moved the card to Done.");

            _model.AddScript(hand, "Handed over in the room.");
            _model.QueueToolCall("kanban.hand_off", $$"""{"taskId":"{{card:D}}","toAgentId":"{{_engineer:D}}","message":"The add fix is yours, {{eng}}: read the fix-add-notes skill first, then code it and move the card to Review."}""", hand);
            await SendAsync(room, "Hand the card over. " + hand, [_architect], cts.Token);
            Check(await WaitAsync(async () => await ScalarAsync("SELECT owner_agent_id::text FROM tasks WHERE id = $1", card, ct) == _engineer.ToString("D"), 90, ct), "planner handed the card to the engineer (kanban.hand_off)");
            var handSeq = long.Parse(await ScalarAsync("SELECT seq::text FROM entry_ref WHERE gc_id = $1 AND ref_kind = 'task' AND ref_id = $2 ORDER BY seq DESC LIMIT 1", room, card.ToString("D"), ct) ?? "0", CultureInfo.InvariantCulture);
            Check(handSeq > 0, "hand-off message has the card attached");
            Check((await ColumnAsync("SELECT target_principal_id::text FROM gc_mention WHERE gc_id = $1 AND seq = " + handSeq, room, ct)).SequenceEqual([_engineer.ToString("D")]), "hand-off message pings the engineer");
            Check(await ScalarAsync("SELECT count(*)::text FROM gc_message m JOIN gc_mention x ON x.gc_id = m.gc_id AND x.seq = m.first_seq WHERE m.gc_id = $1 AND m.author_id = '00000000-0000-0000-0000-000000000000' AND x.target_principal_id = '" + _engineer.ToString("D") + "'", room, ct) == "0",
                "hand-off is one chat line: the assignment adds no second system ping");

            // 4. The engineer works, then the card reaches Review and the pass asks the reviewer in the chat.
            Check(await WaitStateAsync(card, "review", 240, ct), "engineer moved the card to Review");
            var reviewSeq = await WaitMentionAsync(room, _reviewer, handSeq, 120, ct);
            Check(reviewSeq > 0, "review request pings the reviewer in the chat");
            Check(await WaitSeqAsync(room, _reviewer, reviewSeq + 1, 90, ct) > 0, "reviewer answers the first request in the chat");
            var remindSeq = await WaitMentionAsync(room, _reviewer, reviewSeq + 1, 180, ct);
            Check(remindSeq > 0, "silent reviewer is asked again in the chat (re-ask)");

            // 5. The reviewer reviews (the review tool posts its result in the chat) and the card reaches Done.
            Check(await WaitStateAsync(card, "done", 240, ct), "card reached Done");
            Check(await ScalarAsync("SELECT (review_approved_by IN (SELECT agent_id FROM agent WHERE role = 'Reviewer'))::text FROM tasks WHERE id = $1", card, ct) == "true", "the reviewer's approval is on the card");
            Check(await WaitSeqAsync(room, _reviewer, remindSeq + 1, 60, ct) > 0, "reviewer answers the reminder in the chat");
            return await FinishAsync(room, card, ct);
        }
        catch (OperationCanceledException)
        {
            _failures.Add("timed out");
            return 1;
        }
        finally
        {
            await cts.CancelAsync();
            try
            {
                await run;
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private async Task<int> FinishAsync(Guid room, Guid card, CancellationToken ct)
    {
        Console.WriteLine();
        Console.WriteLine("== chat as a client reads it");
        if (room != default)
        {
            await PrintChatAsync(room, ct);
        }

        Console.WriteLine();
        Console.WriteLine("== evidence");
        foreach (var sql in new[]
        {
            "SELECT 'turn ' || a.name || ' ' || t.wake_reason || ' ' || t.status FROM turn t JOIN agent a ON a.agent_id = t.agent_id ORDER BY t.started_at",
            "SELECT 'tool ' || tool || ':' || status FROM tool_calls ORDER BY started_at",
            "SELECT 'episode ' || a.name || ' ' || count(*) FROM vault_docs v JOIN agent a ON v.path LIKE 'agents/' || a.agent_id || '/memory/episodes/%' GROUP BY a.name",
            "SELECT 'card ' || state || ' v' || version || ' approved=' || (review_approved_by IS NOT NULL) FROM tasks",
            "SELECT 'skill ' || name || ' ' || state FROM skill_version",
            "SELECT 'skill grant ' || name || ' ' || agent_id FROM skill_grant",
        })
        {
            try
            {
                await using var cmd = _db.CreateCommand(sql);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    Console.WriteLine(reader.GetString(0));
                }
            }
            catch (PostgresException e)
            {
                Console.WriteLine("(" + e.MessageText + ")");
            }
        }

        // What each tool answered the model, once each (a refused or failed call shows its reason here).
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var request in _model.Requests)
        {
            using var body = JsonDocument.Parse(request.Body);
            foreach (var m in body.RootElement.GetProperty("messages").EnumerateArray())
            {
                if (m.TryGetProperty("role", out var role) && role.GetString() == "tool" && m.TryGetProperty("content", out var content) && seen.Add(content.ToString()))
                {
                    var text = content.ToString();
                    Console.WriteLine("tool result: " + (text.Length > 300 ? text[..300] + "..." : text).Replace('\n', ' '));
                }
            }
        }

        // Memory episodes and the skill load are part of the loop, not extras.
        Check(await CountAsync("SELECT count(*) FROM vault_docs WHERE path LIKE 'agents/" + _engineer.ToString("D") + "/memory/episodes/%'", ct) > 0, "engineer's turn left a memory episode in the Vault");
        Check(seen.Any(t => t.Contains("\"name\":\"" + _skill + "\"", StringComparison.Ordinal) && t.Contains("\"ok\":true", StringComparison.Ordinal) && t.Contains("\"digest\"", StringComparison.Ordinal)), "engineer loaded the approved skill (skills.load answered with its text)");
        Check(await CountAsync("SELECT count(*) FROM turn t JOIN agent a ON a.agent_id = t.agent_id WHERE a.role = 'Reviewer' AND t.status = 'completed'", ct) >= 2, "reviewer took two completed turns (ask and reminder)");

        Console.WriteLine();
        Console.WriteLine("== result");
        foreach (var f in _failures)
        {
            Console.WriteLine("FAIL " + f);
        }

        Console.WriteLine(_failures.Count == 0 ? "TEAM LOOP PROVEN" : $"TEAM LOOP FAILED ({_failures.Count})");
        return _failures.Count == 0 ? 0 : 1;
    }

    private async Task PrintChatAsync(Guid room, CancellationToken ct)
    {
        var page = await _client.RequestAsync<GcHistory, GcPage>(WireTypes.GcHistory, new GcHistory(room, long.MaxValue, 100), ct);
        foreach (var m in page.Items)
        {
            var mentions = m.Mentions is { Count: > 0 } ? " [pings " + string.Join(", ", m.Mentions.Select(Name)) + "]" : "";
            var refs = await ColumnAsync("SELECT ref_kind || ':' || left(ref_id, 40) FROM entry_ref WHERE gc_id = $1 AND seq = " + m.N, room, ct);
            var text = m.Text.Length > 220 ? m.Text[..220] + "..." : m.Text;
            Console.WriteLine($"#{m.N} {m.AuthorName ?? "?"}{mentions}{(refs.Count > 0 ? " [attached " + string.Join(", ", refs) + "]" : "")}: {text.Replace('\n', ' ')}");
        }

        string Name(Guid id) => id == _engineer ? "Backend Engineer" : id == _reviewer ? "Reviewer" : id == _architect ? "Architect" : id.ToString("D")[..8];
    }

    private async Task<string?> ApproveSkillAsync(HttpClient http, OwnerDevice owner, CancellationToken ct)
    {
        using var reg = await http.PostAsync($"/skills/{_skill}/register", null, ct);
        var body = await reg.Content.ReadAsStringAsync(ct);
        Console.WriteLine($"skill register: HTTP {(int)reg.StatusCode} {body}");
        if (!reg.IsSuccessStatusCode)
        {
            return null;
        }

        var digest = JsonElement.Parse(body).GetProperty("digest").GetString()!;
        using var review = await http.PostAsync($"/skills/{_skill}/versions/{digest}/review", null, ct);
        Console.WriteLine($"skill review: HTTP {(int)review.StatusCode}");
        if (!review.IsSuccessStatusCode && (await http.GetStringAsync("/skills", ct)).Contains("\"state\":\"approved\"", StringComparison.Ordinal))
        {
            // A rerun on the same install: this digest was approved before.
            using var again = await http.PutAsync($"/skills/{_skill}/grants/{_engineer:D}", null, ct);
            return again.IsSuccessStatusCode ? digest : null;
        }

        var (p, sig) = owner.Sign("skills.approve", SHA256.HashData(Encoding.UTF8.GetBytes("skill:" + _skill + "\n" + digest)));
        var dto = new GrantBody(p.Action, p.ApprovalId, Convert.ToHexString(p.ArgsHash).ToLowerInvariant(), p.HumanId, p.DeviceId, p.IssuedAt.ToUnixTimeMilliseconds(), p.ExpiresAt.ToUnixTimeMilliseconds(), Convert.ToHexString(p.Nonce).ToLowerInvariant(), Convert.ToBase64String(sig));
        using var approve = await http.PostAsJsonAsync($"/skills/{_skill}/versions/{digest}/approve", dto, ct);
        Console.WriteLine($"skill approve: HTTP {(int)approve.StatusCode} {await approve.Content.ReadAsStringAsync(ct)}");
        using var grant = await http.PutAsync($"/skills/{_skill}/grants/{_engineer:D}", null, ct);
        Console.WriteLine($"skill grant: HTTP {(int)grant.StatusCode}");
        return approve.IsSuccessStatusCode && grant.IsSuccessStatusCode ? digest : null;
    }

    // What a fresh install still has no path for, named: the roadmap objective is a Vault document the indexer would write from a real Vault commit; the planner is a member
    // of the proof room because hire adds nobody to a chat; the engineer's skills.load and the reviewer's review tools are in no bundle.
    private async Task SeedTeamAsync(CancellationToken ct)
    {
        await using var batch = _db.CreateBatch();
        var vault = Guid.Parse(ReadIntakeVault(o.Require("intake")));
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0) ON CONFLICT DO NOTHING")
        { Parameters = { new() { Value = Seed.ProofGc }, new() { Value = _architect } } });
        batch.BatchCommands.Add(new NpgsqlBatchCommand("""
            INSERT INTO vault_docs (vault_id, path, title, type, area, frontmatter) VALUES
              ($1, 'roadmap/phases/p1.md', 'Phase one', 'plan', 'roadmap', '{"kind":"phase","status":"active"}'::jsonb),
              ($1, 'roadmap/objectives/fix-add.md', 'Fix the add script', 'plan', 'roadmap', '{"kind":"objective","phase":"p1","status":"active","depends_on":[]}'::jsonb)
            ON CONFLICT DO NOTHING
            """)
        { Parameters = { new() { Value = vault } } });
        foreach (var (agent, tool) in new[] { (_engineer, "skills.load"), (_reviewer, "review") })
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO agent_tool_grant (agent_id, tool, granted_by) VALUES ($1, $2, 'install-proof') ON CONFLICT DO NOTHING")
            { Parameters = { new() { Value = agent }, new() { Value = tool } } });
        }

        await batch.ExecuteNonQueryAsync(ct);
    }

    private Task<GcSendResult> SendAsync(Guid gc, string text, Guid[] mentions, CancellationToken ct) =>
        _client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(gc, text, mentions, null), ct);

    private void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
        if (!ok)
        {
            _failures.Add(what);
        }
    }

    private static string Json(object o2) => JsonSerializer.Serialize(o2);

    private int VersionOf(Guid card)
    {
        using var cmd = _db.CreateCommand("SELECT version::text FROM tasks WHERE id = $1");
        cmd.Parameters.AddWithValue(card);
        return int.Parse(cmd.ExecuteScalar() as string ?? "1", CultureInfo.InvariantCulture);
    }

    private async Task<long> WaitSeqAsync(Guid gc, Guid author, long from, int seconds, CancellationToken ct)
    {
        long seq = 0;
        await WaitAsync(async () =>
        {
            await using var cmd = _db.CreateCommand("SELECT coalesce(min(first_seq), 0) FROM gc_message WHERE gc_id = $1 AND author_id = $2 AND first_seq >= $3");
            cmd.Parameters.AddWithValue(gc);
            cmd.Parameters.AddWithValue(author);
            cmd.Parameters.AddWithValue(from);
            seq = (long)(await cmd.ExecuteScalarAsync(ct) ?? 0L);
            return seq > 0;
        }, seconds, ct);
        return seq;
    }

    private async Task<long> WaitMentionAsync(Guid gc, Guid target, long after, int seconds, CancellationToken ct)
    {
        long seq = 0;
        await WaitAsync(async () =>
        {
            await using var cmd = _db.CreateCommand("SELECT coalesce(min(seq), 0) FROM gc_mention WHERE gc_id = $1 AND target_principal_id = $2 AND seq > $3");
            cmd.Parameters.AddWithValue(gc);
            cmd.Parameters.AddWithValue(target);
            cmd.Parameters.AddWithValue(after);
            seq = (long)(await cmd.ExecuteScalarAsync(ct) ?? 0L);
            return seq > 0;
        }, seconds, ct);
        return seq;
    }

    private async Task<bool> WaitStateAsync(Guid card, string state, int seconds, CancellationToken ct) =>
        await WaitAsync(async () => await ScalarAsync("SELECT state FROM tasks WHERE id = $1", card, ct) == state, seconds, ct);

    private async Task<Guid> WaitGuidAsync(string sql, int seconds, CancellationToken ct)
    {
        Guid id = default;
        await WaitAsync(async () =>
        {
            await using var cmd = _db.CreateCommand(sql);
            if (await cmd.ExecuteScalarAsync(ct) is string s && Guid.TryParse(s, out var g))
            {
                id = g;
            }

            return id != default;
        }, seconds, ct);
        return id;
    }

    private static async Task<bool> WaitAsync(Func<Task<bool>> condition, int seconds, CancellationToken ct)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(1000, ct);
        }

        return await condition();
    }

    private async Task<long> CountAsync(string sql, CancellationToken ct)
    {
        await using var cmd = _db.CreateCommand(sql);
        return (long)(await cmd.ExecuteScalarAsync(ct) ?? 0L);
    }

    private async Task<string?> ScalarAsync(string sql, Guid arg, CancellationToken ct)
    {
        await using var cmd = _db.CreateCommand(sql);
        cmd.Parameters.AddWithValue(arg);
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    private async Task<string?> ScalarAsync(string sql, Guid arg, string arg2, CancellationToken ct)
    {
        await using var cmd = _db.CreateCommand(sql);
        cmd.Parameters.AddWithValue(arg);
        cmd.Parameters.AddWithValue(arg2);
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    private async Task<List<string>> ColumnAsync(string sql, Guid arg, CancellationToken ct)
    {
        var list = new List<string>();
        await using var cmd = _db.CreateCommand(sql);
        cmd.Parameters.AddWithValue(arg);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(reader.GetString(0));
        }

        return list;
    }

    private async Task<string> GitAsync(string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, WorkingDirectory = _repo };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("safe.directory=*");
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var p = Process.Start(psi)!;
        var text = await p.StandardOutput.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        return text;
    }

    private static Guid ReadCompanyProject(string intakeFile)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(intakeFile));
        return Guid.Parse(doc.RootElement.GetProperty("Bazaar").GetProperty("Intake").GetProperty("ProjectId").GetString()!);
    }

    private static string ReadIntakeVault(string intakeFile)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(intakeFile));
        return doc.RootElement.GetProperty("Bazaar").GetProperty("Intake").GetProperty("VaultId").GetString()!;
    }
}
