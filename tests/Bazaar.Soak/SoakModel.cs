using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Soak;

/// <summary>Faults the scripted model injects, so the soak shows what the server does when the model is slow or failing.</summary>
public sealed record ModelFaults(double SlowProbability, TimeSpan SlowDelay, double FailProbability, TimeSpan BaseDelayMax);

/// <summary>
/// The scripted model of the soak: an OpenAI-compatible <c>/v1/chat/completions</c> endpoint on loopback that streams a fixed reply, or one scripted tool call when the
/// last user message carries a registered marker. It is the same idea as the end-to-end harness stub, but it lives for the whole soak, survives host restarts, never consumes a
/// scripted call (a retried turn gets the same call) and injects slow and failing calls.
/// </summary>
public sealed class SoakModel : IAsyncDisposable
{
    public const string ModelId = "soak-model";

    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, (string Tool, string ArgumentsJson)> _calls = new();
    private readonly ConcurrentDictionary<string, (string Tool, Func<Task<string?>> ArgumentsJson)> _dynamicCalls = new();
    private readonly ModelFaults _faults;
    private readonly Random _random = new();
    private int _active;
    private int _peak;
    private long _requests;
    private long _toolCalls;
    private long _slow;
    private long _failed;

    private SoakModel(WebApplication app, int port, ModelFaults faults)
    {
        _app = app;
        _faults = faults;
        Port = port;
    }

    public int Port { get; }

    public string BaseUrl => $"http://127.0.0.1:{Port}/v1";

    private long _toolRefusals;

    public string Summary => $"requests={Interlocked.Read(ref _requests)} tool_calls={Interlocked.Read(ref _toolCalls)} slow={Interlocked.Read(ref _slow)} failed={Interlocked.Read(ref _failed)} tool_refusals={Interlocked.Read(ref _toolRefusals)} peak_concurrent={_peak}";

    /// <summary>Scripts the model: a request whose last user message contains <paramref name="marker"/> and that offers tools answers with this one tool call.</summary>
    public void Script(string marker, string tool, string argumentsJson) => _calls[marker] = (tool, argumentsJson);

    /// <summary>Like <see cref="Script"/>, but the arguments are worked out when the request arrives (null means "answer with text"), for a call that names a row the soak does not know yet.</summary>
    public void ScriptLater(string marker, string tool, Func<Task<string?>> argumentsJson) => _dynamicCalls[marker] = (tool, argumentsJson);

    public static async Task<SoakModel> StartAsync(int port, ModelFaults faults)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        var app = builder.Build();
        var holder = new SoakModel[1];

        app.MapPost("/v1/chat/completions", async (HttpContext http) =>
        {
            var model = holder[0];
            return await model.HandleAsync(http);
        });

        await app.StartAsync();
        var actual = new Uri(app.Urls.First()).Port;
        holder[0] = new SoakModel(app, actual, faults);
        return holder[0];
    }

    private async Task<IResult> HandleAsync(HttpContext http)
    {
        var now = Interlocked.Increment(ref _active);
        int seen;
        while (now > (seen = Volatile.Read(ref _peak)) && Interlocked.CompareExchange(ref _peak, now, seen) != seen)
        {
        }

        try
        {
            Interlocked.Increment(ref _requests);
            using var doc = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted);
            var lastUser = "";
            var lastRole = "";
            var lastTool = "";
            var toolResults = 0;
            if (doc.RootElement.TryGetProperty("messages", out var messages))
            {
                foreach (var m in messages.EnumerateArray())
                {
                    lastRole = m.TryGetProperty("role", out var role) ? role.GetString() ?? "" : "";
                    if (lastRole == "tool")
                    {
                        toolResults++;
                    }

                    if (lastRole == "tool" && m.TryGetProperty("content", out var toolContent))
                    {
                        lastTool = toolContent.ValueKind == JsonValueKind.String ? toolContent.GetString() ?? "" : toolContent.ToString();
                    }

                    if (lastRole == "user" && m.TryGetProperty("content", out var c))
                    {
                        lastUser = c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : c.ToString();
                    }
                }
            }

            if (lastRole == "tool" && System.Text.RegularExpressions.Regex.IsMatch(lastTool, "\"ok\"\\s*:\\s*false"))
            {
                // A tool the model called answered with a refusal: logged, because the card then silently stays where it was.
                Interlocked.Increment(ref _toolRefusals);
                Console.WriteLine($"{DateTimeOffset.UtcNow:HH:mm:ss} tool refused: {(lastTool.Length > 300 ? lastTool[..300] : lastTool)}");
            }

            var offeredTools = doc.RootElement.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Array && tools.GetArrayLength() > 0;
            double roll;
            double slowRoll;
            int delayMs;
            lock (_random)
            {
                roll = _random.NextDouble();
                slowRoll = _random.NextDouble();
                delayMs = _random.Next(50, Math.Max(51, (int)_faults.BaseDelayMax.TotalMilliseconds));
            }

            if (roll < _faults.FailProbability)
            {
                Interlocked.Increment(ref _failed);
                return Results.StatusCode(503);
            }

            if (slowRoll < _faults.SlowProbability)
            {
                Interlocked.Increment(ref _slow);
                delayMs = (int)_faults.SlowDelay.TotalMilliseconds;
            }

            await Task.Delay(delayMs, http.RequestAborted);
            http.Response.ContentType = "text/event-stream";
            // An assignment turn's text starts with the assigned card and ends with the chat's latest message, which can be another probe's marker. The card (the earliest
            // match, scripted ahead of time or resolved when asked) is what the turn is for.
            KeyValuePair<string, (string Tool, string ArgumentsJson)> call = default;
            if (offeredTools)
            {
                var ranked = _calls.Select(kv => (kv.Key, At: lastUser.IndexOf(kv.Key, StringComparison.Ordinal), Fixed: (string?)kv.Value.ArgumentsJson, Tool: kv.Value.Tool, Later: (Func<Task<string?>>?)null))
                    .Concat(_dynamicCalls.Select(kv => (kv.Key, At: lastUser.IndexOf(kv.Key, StringComparison.Ordinal), Fixed: (string?)null, Tool: kv.Value.Tool, Later: (Func<Task<string?>>?)kv.Value.ArgumentsJson)))
                    .Where(c => c.At >= 0)
                    .OrderBy(c => c.At);
                // A turn can carry several assignments (two wakes claimed together); each tool result moves on to the next marker, as a model would.
                foreach (var candidate in ranked.Skip(toolResults))
                {
                    var arguments = candidate.Later is null ? candidate.Fixed : await candidate.Later();
                    if (arguments is null)
                    {
                        continue;
                    }

                    call = new KeyValuePair<string, (string Tool, string ArgumentsJson)>(candidate.Key, (candidate.Tool, arguments));
                    break;
                }
            }

            if (call.Key is not null)
            {
                Interlocked.Increment(ref _toolCalls);
                await WriteAsync(http, new { model = ModelId, choices = new[] { new { delta = new { tool_calls = new[] { new { index = 0, id = "call_soak", type = "function", function = new { name = call.Value.Tool, arguments = call.Value.ArgumentsJson } } } }, finish_reason = (string?)null } } });
                await WriteAsync(http, new { model = ModelId, choices = new[] { new { delta = new { content = (string?)null }, finish_reason = "tool_calls" } } });
            }
            else
            {
                var tokens = string.Join(' ', System.Text.RegularExpressions.Regex.Matches(lastUser, @"soak-[a-z]+:[0-9a-f]{32}").Select(m => m.Value).Distinct());
                var reply = "Soak reply: " + (tokens.Length > 0 ? tokens : lastUser.Length > 200 ? lastUser[..200] : lastUser);
                await WriteAsync(http, new { model = ModelId, choices = new[] { new { delta = new { content = reply }, finish_reason = (string?)null } } });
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
        finally
        {
            Interlocked.Decrement(ref _active);
        }
    }

    private static async Task WriteAsync(HttpContext http, object chunk)
    {
        var json = JsonSerializer.Serialize(chunk);
        await http.Response.Body.WriteAsync(Encoding.UTF8.GetBytes($"data: {json}\n\n"), http.RequestAborted);
        await http.Response.Body.FlushAsync(http.RequestAborted);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
