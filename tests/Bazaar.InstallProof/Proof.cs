using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Approvals;
using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;
using Npgsql;

namespace Bazaar.InstallProof;

/// <summary>
/// The proof (docs/design/34, "Fresh-install proof"): on an install made by scripts/install/install-linux.sh with the coding and team setup applied, the owner pins a chat message as a
/// card and moves it to Ready; dispatch offers it to the engineer, who claims it, codes in the process guest, runs the server-owned checks, commits on its own branch, schedules a
/// follow-up and moves the card to Review. Every step is the real host; the model upstream is scripted (the same stub the end-to-end tests use).
/// </summary>
public sealed class Proof(Options o)
{
    private const string _fix = "*** Begin Patch\n*** Update File: src/add.sh\n@@\n # add two integers\n-echo $(($1 - $2))\n+echo $(($1 + $2))\n*** End Patch";

    private readonly Guid _engineer = Guid.Parse(o.Require("engineer"));
    private readonly string _repo = o.Require("repo");
    private readonly TimeSpan _timeout = TimeSpan.FromSeconds(o.GetInt("timeout-seconds", 300));
    private readonly bool _forge = o.Get("forge", "") != "";
    private NpgsqlDataSource _db = null!;
    private StubModelServer? _model;

    private const string _pushArgs = """{"title":"Fix add so it adds","body":"Fixes add in the sample repo: it subtracted."}""";

    public async Task<int> RunAsync()
    {
        var ct = CancellationToken.None;
        _db = NpgsqlDataSource.Create(o.Require("db"));
        await using var model = await StubModelServer.StartAsync(o.GetInt("model-port", 7391));
        _model = model;
        Console.WriteLine($"model {model.BaseUrl}");
        var projectId = ReadCompanyProject(o.Require("intake"));
        var client = new WireClient(
            new WebSocketWireTransportFactory(new Uri(o.Require("ws"))), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "install-proof", DeviceClass = "headless", ClientBuild = "0.0.0-proof", Credential = o.Require("token") },
            TimeProvider.System);
        using var cts = new CancellationTokenSource(_timeout);
        var run = client.RunAsync(cts.Token);
        try
        {
            await client.SubscribeAsync(WireStreams.GcPrefix + Seed.ProofGc.ToString("D"), cts.Token);
            var sent = await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(Seed.ProofGc, "Please fix add in the sample repo: it subtracts.", null, null), cts.Token);
            Guid messageId;
            await using (var cmd = _db.CreateCommand("SELECT message_id FROM gc_message WHERE gc_id = $1 AND first_seq = $2"))
            {
                cmd.Parameters.AddWithValue(Seed.ProofGc);
                cmd.Parameters.AddWithValue(sent.N);
                messageId = (Guid)(await cmd.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("The sent message is not in the log."));
            }

            var created = await client.RequestAsync<KanbanCardCreateRequest, KanbanCardCreateReply>(WireTypes.BoardCardCreate, new KanbanCardCreateRequest(projectId, Seed.ProofGc, messageId, "Fix add in the sample repo"), cts.Token);
            Console.WriteLine($"card create: {created.Status} {created.TaskId} {created.Reason}");
            var card = created.TaskId ?? throw new InvalidOperationException("No card was created: " + created.Reason);
            var marker = card.ToString("D");

            // The model is scripted by card id, so whichever turn carries the card finds its calls waiting. Versions: created 1, Ready 2, the dispatch assignment 3, claimed 4.
            model.QueueToolCall("kanban.transition", $$"""{"taskId":"{{marker}}","to":"in_progress","expectedVersion":3,"reason":"Taking the card."}""", marker);
            model.QueueToolCall("read", """{"path":"src/add.sh"}""", marker);
            model.QueueToolCall("search", """{"pattern":"add","literal":true}""", marker);
            model.QueueToolCall("repo_map", "{}", marker);
            model.QueueToolCall("patch", JsonSerializer.Serialize(new Dictionary<string, string> { ["patch_text"] = _fix }), marker);
            model.QueueToolCall("run_checks", "{}", marker);
            model.QueueToolCall("git_commit", """{"subject":"Fix add so it adds"}""", marker);
            if (_forge)
            {
                model.QueueToolCall("git_push_draft_pr", _pushArgs, marker);
            }

            // The review reads the diff, card, chat and checks of the commit just made (doc 17, "Review context sources"). The checks run once more on the commit itself, because a check run is
            // keyed by the commit it ran at and the first one ran before the commit existed. The review's head commit is the one the card now links (written by ryusei-card-links), read when the model is asked.
            var baseCommit = (await GitAsync(["rev-parse", "main"], ct)).Trim();
            model.QueueToolCall("run_checks", "{}", marker);
            model.QueueToolCall("kanban.transition", $$"""{"taskId":"{{marker}}","to":"review","expectedVersion":4,"reason":"The fix is committed and the checks pass."}""", marker);
            // The reviewer is the hired Reviewer agent; its scripted reply is picked by the "Pull request:" line of the review prompt, and ends in the verdict line (doc 17, "Reviewer session and result sink").
            model.AddScript("Pull request: acme/sample#1", "The fix changes subtraction to addition, the card asks for exactly that and the server check run passed.\nVERDICT: APPROVE");
            model.QueueToolCallWithArguments("review", _ =>
            {
                using var cmd = _db.CreateCommand("SELECT ref FROM task_links WHERE task_id = $1 AND kind = 'commit' LIMIT 1");
                cmd.Parameters.AddWithValue(Guid.Parse(marker));
                var head = cmd.ExecuteScalar() as string ?? throw new InvalidOperationException("The card has no commit link yet.");
                return JsonSerializer.Serialize(new Dictionary<string, object> { ["repository"] = "acme/sample", ["number"] = 1, ["base_commit"] = baseCommit, ["head_commit"] = head });
            }, marker);
            model.QueueToolCall("ryusei.schedule", JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["kind"] = "event",
                ["purpose"] = "Check that the fix for the card merged and the card is Done.",
                ["targets"] = new[] { _engineer.ToString("D") },
                ["spec"] = new Dictionary<string, object> { ["predicate"] = new Dictionary<string, string> { ["kind"] = "pr.merged" } },
            }), marker);

            var moved = await client.RequestAsync<KanbanMoveRequest, KanbanMoveReply>(WireTypes.BoardMove, new KanbanMoveRequest(projectId, card, "ready", 1), cts.Token);
            Console.WriteLine($"card to Ready: {moved.Status} revision {moved.Revision} {moved.Reason}");
            if (moved.Status != KanbanMoveStatuses.Applied)
            {
                return 1;
            }

            var reviewResult = await WatchAsync(card, _forge ? "review" : o.Get("stop-after", "review"), cts.Token);
            if (!_forge || reviewResult != 0)
            {
                return reviewResult;
            }

            return await ForgeLegAsync(client, card, marker, model, cts.Token);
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

    /// <summary>
    /// The forge leg: the owner approves the push with the device key, the engineer's next turn pushes and opens the draft pull request (the card gets its pr link),
    /// the owner signs the squash merge and posts it to the neutral merge route, and the Events poll moves the card to Done.
    /// </summary>
    private async Task<int> ForgeLegAsync(WireClient client, Guid card, string marker, StubModelServer model, CancellationToken ct)
    {
        using var http = new HttpClient { BaseAddress = new Uri(o.Require("base")) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", o.Require("token"));
        var device = await OwnerDevice.EnsureAsync(_db, Path.Combine(o.Require("out"), "owner-device.key"), ct);

        // An untainted push by a granted agent needs no approval (doc 17: tier 1; harness.push_always_approve is off), so the draft PR opens in the dispatch turn.
        Console.WriteLine("forge leg: waiting for the pr link");
        string? prRef = null;
        var watch = Stopwatch.StartNew();
        while (prRef is null)
        {
            ct.ThrowIfCancellationRequested();
            await using var cmd = _db.CreateCommand("SELECT ref FROM task_links WHERE task_id = $1 AND kind = 'pr'");
            cmd.Parameters.AddWithValue(card);
            prRef = await cmd.ExecuteScalarAsync(ct) as string;
            if (prRef is null)
            {
                await Task.Delay(2000, ct);
            }
        }

        Console.WriteLine($"[{watch.Elapsed.TotalSeconds,5:0}s] card pr link {prRef}");
        var hash = prRef.LastIndexOf('#');
        var number = long.Parse(prRef[(hash + 1)..], System.Globalization.CultureInfo.InvariantCulture);
        var slash = prRef.IndexOf('/', StringComparison.Ordinal);
        var owner = prRef[..slash];
        var repo = prRef[(slash + 1)..hash];

        using var forge = new HttpClient(TrustingHandler(o.Require("forge-cert"))) { BaseAddress = new Uri(o.Require("forge")) };
        var pull = await forge.GetFromJsonAsync<JsonElement>($"repos/{owner}/{repo}/pulls/{number}", ct);
        var head = pull.GetProperty("head").GetProperty("sha").GetString()!;
        Console.WriteLine($"pull request {prRef} draft={pull.GetProperty("draft").GetBoolean()} head {head[..7]}");

        // Every forge step is a visible line in the card's chat (doc 12, "Forge steps in the card's chat"): the draft PR and the review request exist before the merge.
        if (!await ExpectChatLinesAsync(client, [$"Draft pull request {prRef} opened for card", "Review requested: card"], ct))
        {
            return 1;
        }

        var merge = await device.MergeAsync(http, "github", owner, repo, number, head, "Fix add so it adds (#" + number + ")", "Signed-off-by: Owner <owner@bazaar.invalid>", ct);
        Console.WriteLine($"owner-signed merge: HTTP {merge.Status} {merge.Body}");
        if (merge.Status != 200)
        {
            return 1;
        }

        var done = await WatchAsync(card, "done", ct);
        if (done == 0 && !await ExpectChatLinesAsync(client, [$"Pull request {prRef} was merged, so card"], ct))
        {
            return 1;
        }

        var mainLog = (await GitAsync(["--git-dir", o.Require("forge-bare"), "log", "main", "--oneline", "-3"], ct)).Trim();
        Console.WriteLine("forge main: " + mainLog);
        return done;
    }

    /// <summary>Reads the card's origin chat over the wire until every wanted line is in it (they are posted after the step commits, so a short wait is normal).</summary>
    private static async Task<bool> ExpectChatLinesAsync(WireClient client, string[] wanted, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(90);
        string[] missing;
        while (true)
        {
            var page = await client.RequestAsync<GcHistory, GcPage>(WireTypes.GcHistory, new GcHistory(Seed.ProofGc, long.MaxValue, 200), ct);
            missing = [.. wanted.Where(w => !page.Items.Any(m => m.Text.Contains(w, StringComparison.Ordinal)))];
            if (missing.Length == 0)
            {
                foreach (var w in wanted)
                {
                    Console.WriteLine("chat line over the wire: " + page.Items.First(m => m.Text.Contains(w, StringComparison.Ordinal)).Text);
                }

                return true;
            }

            if (DateTimeOffset.UtcNow > deadline)
            {
                Console.WriteLine("FAIL missing chat lines: " + string.Join(" | ", missing));
                return false;
            }

            await Task.Delay(2000, ct);
        }
    }

    private static HttpClientHandler TrustingHandler(string pemFile)
    {
        var cert = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(System.Security.Cryptography.PemEncoding.Find(File.ReadAllText(pemFile)) is var f ? Convert.FromBase64String(File.ReadAllText(pemFile)[f.Base64Data]) : []);
        return new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, c, _, _) => c is not null && c.GetCertHashString() == cert.GetCertHashString() };
    }

    private async Task<int> WatchAsync(Guid card, string stopAfter, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        string last = "";
        while (!ct.IsCancellationRequested)
        {
            var state = await StateAsync(card, ct);
            if (state != last)
            {
                Console.WriteLine($"[{watch.Elapsed.TotalSeconds,5:0}s] {state}");
                last = state;
            }

            if (state.StartsWith("card review", StringComparison.Ordinal) && stopAfter == "review" && (state.Contains("review:succeeded", StringComparison.Ordinal) || state.Contains("review:failed", StringComparison.Ordinal)))
            {
                return await ReportAsync(card, ct);
            }

            if (state.StartsWith("card done", StringComparison.Ordinal))
            {
                return await ReportAsync(card, ct);
            }

            await Task.Delay(2000, ct).ConfigureAwait(false);
        }

        Console.WriteLine("TIMEOUT: " + last);
        await ReportAsync(card, CancellationToken.None);
        return 1;
    }

    private async Task<string> StateAsync(Guid card, CancellationToken ct)
    {
        var parts = new List<string>();
        await using (var cmd = _db.CreateCommand("SELECT state || ' v' || version || ' assignee=' || coalesce(owner_agent_id::text, '-') || ' approved=' || (review_approved_by IS NOT NULL) FROM tasks WHERE id = $1"))
        {
            cmd.Parameters.AddWithValue(card);
            parts.Add("card " + (await cmd.ExecuteScalarAsync(ct) as string ?? "missing"));
        }

        await using (var cmd = _db.CreateCommand("SELECT coalesce(string_agg(tool || ':' || status, ' ' ORDER BY started_at), '') FROM tool_calls"))
        {
            parts.Add("tools [" + (await cmd.ExecuteScalarAsync(ct) as string) + "]");
        }

        return string.Join("; ", parts);
    }

    private async Task<int> ReportAsync(Guid card, CancellationToken ct)
    {
        var branches = (await GitAsync(["branch", "--list", "agent/*", "--format=%(refname:short) %(objectname:short) %(subject)"], ct)).Trim();
        Console.WriteLine("branches: " + branches);
        Console.WriteLine("review result: " + ReviewResult());
        await using (var approved = _db.CreateCommand("SELECT 'review approved_by_reviewer=' || (review_approved_by IN (SELECT agent_id FROM agent WHERE role = 'Reviewer')) FROM tasks WHERE id = $1"))
        {
            approved.Parameters.AddWithValue(card);
            Console.WriteLine(await approved.ExecuteScalarAsync(ct));
        }

        // Message text is encrypted, so the chat evidence is the count of the reviewer's own posts in the proof chat.
        await using (var posts = _db.CreateCommand("SELECT 'review posts by reviewer=' || count(*) FROM gc_message m JOIN agent a ON a.agent_id = m.author_id WHERE a.role = 'Reviewer' AND m.gc_id = $1"))
        {
            posts.Parameters.AddWithValue(Seed.ProofGc);
            Console.WriteLine(await posts.ExecuteScalarAsync(ct));
        }

        // Owner ruling 2026-12-12: an assignment is a visible line in the card's chat (doc 12, "Visible assignment line"). Text is sealed, so the evidence is the system-authored
        // messages that mention the dispatched owner in the card's origin GC: at least one, or the offer woke the agent through a hidden queue.
        long assignLines;
        await using (var lines = _db.CreateCommand(
            "SELECT count(*) FROM gc_message m JOIN gc_mention x ON x.gc_id = m.gc_id AND x.seq = m.first_seq JOIN tasks t ON t.origin_gc_id = m.gc_id AND x.target_principal_id = t.owner_agent_id "
            + "WHERE t.id = $1 AND m.author_id = '00000000-0000-0000-0000-000000000000'"))
        {
            lines.Parameters.AddWithValue(card);
            assignLines = (long)(await lines.ExecuteScalarAsync(ct) ?? 0L);
            Console.WriteLine("assignment lines in the card's chat=" + assignLines);
        }

        if (assignLines < 1)
        {
            Console.WriteLine("FAIL: no visible assignment line in the card's chat");
            return 1;
        }

        foreach (var sql in new[] { "SELECT 'check_run build=' || coalesce(build_exit_code::text, '-') || ' flags=' || cardinality(flags) FROM check_runs", "SELECT 'trigger ' || kind || ' ' || state FROM ryusei_trigger", "SELECT 'card link ' || kind || ' ' || ref FROM task_links" })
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

        return (await StateAsync(card, ct)).StartsWith("card review", StringComparison.Ordinal) || (await StateAsync(card, ct)).StartsWith("card done", StringComparison.Ordinal) ? 0 : 1;
    }

    // What the model was told after the review call: the tool messages of the last model request, the one three after the git_commit result (the second run_checks and the move to Review come first).
    private string ReviewResult()
    {
        var last = _model?.Requests.LastOrDefault();
        if (last is null)
        {
            return "(no model request)";
        }

        using var doc = JsonDocument.Parse(last.Body);
        var tools = new List<string>();
        foreach (var m in doc.RootElement.GetProperty("messages").EnumerateArray())
        {
            if (m.TryGetProperty("role", out var role) && role.GetString() == "tool" && m.TryGetProperty("content", out var c))
            {
                tools.Add(c.ToString());
            }
        }

        var at = tools.FindIndex(t => t.Contains("\"sha\"", StringComparison.Ordinal));
        return at >= 0 && at + 3 < tools.Count ? tools[at + 3] : "(no review message)";
    }

    private async Task<string> GitAsync(string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, WorkingDirectory = _repo };
        // The repo belongs to the host's service user; this process runs as root.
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
}
