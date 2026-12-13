using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Bazaar.LoopSoak;

/// <summary>
/// The scripted model of the work-loop soak: an OpenAI-compatible endpoint on loopback that plays three roles by what the request offers and says, with no marker
/// protocol. A request that offers <c>kanban.create_task</c> is the planner: it makes two cards on objectives named in its context, then answers. A request that offers
/// <c>git_commit</c> is an engineer: it claims the card it was woken for, adds a note file, runs the server's checks, commits and moves the card to Review, one call per
/// model turn, reading the card's version from the database. A fraction of cards stall once (the engineer claims, then stops without finishing) and a few never finish,
/// so revive and reassign are exercised. Everything else gets a short text reply. It lives for the whole soak (host restarts do not reset it) and injects slow and failing calls.
/// </summary>
public sealed partial class LoopModel : IAsyncDisposable
{
    public const string ModelId = "stub-model";

    private readonly WebApplication _app;
    private readonly NpgsqlDataSource _db;
    private readonly double _slowP;
    private readonly TimeSpan _slowDelay;
    private readonly double _failP;
    private readonly double _stallP;
    private readonly double _zombieP;
    private readonly Random _random = new();
    private readonly ConcurrentDictionary<Guid, string> _fate = new();
    private readonly ConcurrentDictionary<Guid, bool> _stalledOnce = new();
    private long _requests, _plannerCalls, _engineerCalls, _otherCalls, _cardsMade, _claims, _commits, _reviews, _stalls, _zombieStalls, _slow, _failed, _refusals, _noObjective;
    private int _counter;

    private LoopModel(WebApplication app, NpgsqlDataSource db, Options o)
    {
        _app = app;
        _db = db;
        _slowP = o.GetDouble("slow-probability", 0.002);
        _slowDelay = TimeSpan.FromSeconds(o.GetInt("slow-seconds", 135));
        _failP = o.GetDouble("fail-probability", 0.005);
        _stallP = o.GetDouble("stall-probability", 0.15);
        _zombieP = o.GetDouble("zombie-probability", 0.03);
    }

    public string Summary =>
        $"requests={Interlocked.Read(ref _requests)} planner_calls={_plannerCalls} cards_made={_cardsMade} no_objective_answers={_noObjective} engineer_calls={_engineerCalls} claims={_claims} commits={_commits} reviews={_reviews} " +
        $"stalls_once={_stalls} zombie_stalls={_zombieStalls} other_calls={_otherCalls} slow={_slow} failed={_failed} tool_refusals={_refusals}";

    public static async Task<LoopModel> StartAsync(int port, NpgsqlDataSource db, Options o)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        var app = builder.Build();
        var model = new LoopModel(app, db, o);
        app.MapPost("/v1/chat/completions", (Delegate)model.HandleAsync);
        await app.StartAsync();
        return model;
    }

    [GeneratedRegex(@"roadmap/objectives/[a-z0-9\-]+\.md")]
    private static partial Regex ObjectivePattern();

    [GeneratedRegex(@"[Cc]ard\s+""?([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})")]
    private static partial Regex CardPattern();

    private async Task<IResult> HandleAsync(HttpContext http)
    {
        try
        {
            Interlocked.Increment(ref _requests);
            using var doc = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted);
            var text = new StringBuilder();
            var called = new List<string>();
            var lastTool = "";
            var lastRole = "";
            var lastUser = new StringBuilder();
            if (doc.RootElement.TryGetProperty("messages", out var messages))
            {
                foreach (var m in messages.EnumerateArray())
                {
                    lastRole = m.TryGetProperty("role", out var r) ? r.GetString() ?? "" : "";
                    var content = m.TryGetProperty("content", out var c) ? (c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : c.ToString()) : "";
                    text.AppendLine(content);
                    if (lastRole == "user")
                    {
                        // A turn's own calls follow its last user message. Earlier turns of the same agent are history: counting their calls made a
                        // resumed card look committed (soak v3: needs_links until the repeat guard tripped).
                        called.Clear();
                        lastUser.Clear();
                        lastUser.Append(content);
                    }

                    if (lastRole == "tool")
                    {
                        lastTool = content;
                    }

                    if (lastRole == "assistant" && m.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var call in calls.EnumerateArray())
                        {
                            if (call.TryGetProperty("function", out var fn) && fn.TryGetProperty("name", out var n))
                            {
                                called.Add(n.GetString() ?? "");
                            }
                        }
                    }
                }
            }

            if (lastRole == "tool" && Regex.IsMatch(lastTool, "\"ok\"\\s*:\\s*false"))
            {
                Interlocked.Increment(ref _refusals);
                Console.WriteLine($"{DateTimeOffset.UtcNow:HH:mm:ss} tool refused: {(lastTool.Length > 240 ? lastTool[..240] : lastTool)}");
            }

            var offered = new HashSet<string>(StringComparer.Ordinal);
            if (doc.RootElement.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Array)
            {
                foreach (var t in tools.EnumerateArray())
                {
                    if (t.TryGetProperty("function", out var fn) && fn.TryGetProperty("name", out var n))
                    {
                        offered.Add(n.GetString() ?? "");
                    }
                }
            }

            double failRoll, slowRoll;
            int delayMs;
            lock (_random)
            {
                failRoll = _random.NextDouble();
                slowRoll = _random.NextDouble();
                delayMs = _random.Next(300, 1500);
            }

            if (failRoll < _failP)
            {
                Interlocked.Increment(ref _failed);
                return Results.StatusCode(503);
            }

            if (slowRoll < _slowP)
            {
                Interlocked.Increment(ref _slow);
                delayMs = (int)_slowDelay.TotalMilliseconds;
            }

            await Task.Delay(delayMs, http.RequestAborted);
            var full = text.ToString();
            (string Tool, string Args)? next;
            if (offered.Contains("kanban.create_task"))
            {
                Interlocked.Increment(ref _plannerCalls);
                next = PlannerStep(full, called);
            }
            else if (offered.Contains("git_commit") && lastUser.ToString().Contains("Your shift is ending and you rest after this turn", StringComparison.Ordinal))
            {
                // The wrap-up turn (doc 09) is no task session: no worktree is bound, so patch and commit have nothing to write in. The scripted
                // engineer only stops. (Run 5 moved the card to Review here, was refused needs_links 20 times and tripped the repeat-call guard.)
                Interlocked.Increment(ref _otherCalls);
                next = null;
            }
            else if (offered.Contains("git_commit"))
            {
                Interlocked.Increment(ref _engineerCalls);
                next = await EngineerStepAsync(lastUser.Length > 0 && CardPattern().IsMatch(lastUser.ToString()) ? lastUser.ToString() : full, called, http.RequestAborted);
            }
            else
            {
                Interlocked.Increment(ref _otherCalls);
                next = null;
            }

            http.Response.ContentType = "text/event-stream";
            if (next is { } call2)
            {
                await WriteAsync(http, new { model = ModelId, choices = new[] { new { delta = new { tool_calls = new[] { new { index = 0, id = "call_loop", type = "function", function = new { name = call2.Tool, arguments = call2.Args } } } }, finish_reason = (string?)null } } });
                await WriteAsync(http, new { model = ModelId, choices = new[] { new { delta = new { content = (string?)null }, finish_reason = "tool_calls" } } });
            }
            else
            {
                await WriteAsync(http, new { model = ModelId, choices = new[] { new { delta = new { content = "Done for now." }, finish_reason = (string?)null } } });
                await WriteAsync(http, new { model = ModelId, choices = new[] { new { delta = new { content = (string?)null }, finish_reason = "stop" } } });
            }

            await WriteAsync(http, new { model = ModelId, choices = Array.Empty<object>(), usage = new { prompt_tokens = 12, completion_tokens = 7, total_tokens = 19 } });
            await http.Response.WriteAsync("data: [DONE]\n\n", http.RequestAborted);
            return Results.Empty;
        }
        catch (OperationCanceledException)
        {
            return Results.Empty;
        }
    }

    private (string, string)? PlannerStep(string text, List<string> called)
    {
        var made = called.Count(c => c == "kanban.create_task");
        if (made >= 2)
        {
            return null;
        }

        var objectives = ObjectivePattern().Matches(text).Select(m => m.Value).Distinct().ToList();
        if (objectives.Count == 0)
        {
            Interlocked.Increment(ref _noObjective);
            return null;
        }

        var n = Interlocked.Increment(ref _counter);
        Interlocked.Increment(ref _cardsMade);
        var objective = objectives[(n + made) % objectives.Count];
        return ("kanban.create_task", JsonSerializer.Serialize(new { title = $"Loop card {n} ({Path.GetFileNameWithoutExtension(objective)})", objective }));
    }

    private async Task<(string, string)?> EngineerStepAsync(string text, List<string> called, CancellationToken ct)
    {
        var match = CardPattern().Match(text);
        if (!match.Success)
        {
            return null;
        }

        var card = Guid.Parse(match.Groups[1].Value);
        await using var cmd = _db.CreateCommand("SELECT state, version FROM tasks WHERE id = $1");
        cmd.Parameters.AddWithValue(card);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        var state = reader.GetString(0);
        var version = reader.GetInt64(1);
        var id8 = card.ToString("N")[..8];
        if (called.Count == 0 && state == "ready")
        {
            _fate.TryAdd(card, Roll());
            Interlocked.Increment(ref _claims);
            return ("kanban.transition", JsonSerializer.Serialize(new { taskId = card, to = "in_progress", expectedVersion = version, reason = "Taking the card." }));
        }

        if (state != "in_progress")
        {
            return null;
        }

        // The card is mine and open. A stall ends the turn here: no pending wake is left, the card stays In progress (the revive pass must notice).
        var fate = _fate.GetOrAdd(card, _ => Roll());
        if (fate == "zombie")
        {
            Interlocked.Increment(ref _zombieStalls);
            return null;
        }

        if (fate == "stall-once" && _stalledOnce.TryAdd(card, true))
        {
            Interlocked.Increment(ref _stalls);
            return null;
        }

        if (!called.Contains("patch"))
        {
            var patch = $"*** Begin Patch\n*** Add File: notes/{id8}-{DateTimeOffset.UtcNow:HHmmss}.md\n+Loop note for card {card:D}\n*** End Patch";
            return ("patch", JsonSerializer.Serialize(new { patch_text = patch }));
        }

        if (!called.Contains("run_checks"))
        {
            return ("run_checks", "{}");
        }

        if (!called.Contains("git_commit"))
        {
            Interlocked.Increment(ref _commits);
            return ("git_commit", JsonSerializer.Serialize(new { subject = $"Add loop note for card {id8}" }));
        }

        Interlocked.Increment(ref _reviews);
        return ("kanban.transition", JsonSerializer.Serialize(new { taskId = card, to = "review", expectedVersion = version, reason = "The note is committed and the checks pass." }));
    }

    private string Roll()
    {
        double r;
        lock (_random)
        {
            r = _random.NextDouble();
        }

        return r < _zombieP ? "zombie" : r < _zombieP + _stallP ? "stall-once" : "normal";
    }

    private static async Task WriteAsync(HttpContext http, object chunk)
    {
        await http.Response.Body.WriteAsync(Encoding.UTF8.GetBytes($"data: {JsonSerializer.Serialize(chunk)}\n\n"), http.RequestAborted);
        await http.Response.Body.FlushAsync(http.RequestAborted);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
