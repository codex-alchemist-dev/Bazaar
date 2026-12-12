using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// A keyless stand-in for a model provider: an OpenAI-compatible <c>/v1/chat/completions</c> endpoint on a loopback port that
/// streams a fixed reply. The real server talks to it through its real gateway (FreeLLMAPI source), so the whole model path
/// runs; only the model is fake. Every request is kept so a test can assert what the agent sent.
/// </summary>
public sealed class StubModelServer : IAsyncDisposable
{
    public const string Model = "stub-model";
    public const string ReplyPrefix = "Stub agent reply: ";

    private readonly WebApplication _app;
    private readonly ConcurrentQueue<StubRequest> _requests = new();
    private readonly ConcurrentQueue<(string Name, string ArgumentsJson, string? WhenPromptContains)> _toolCalls = new();
    private readonly object _toolGate = new();
    private readonly ConcurrentDictionary<string, string> _scripts = new();

    private StubModelServer(WebApplication app, int port)
    {
        _app = app;
        Port = port;
    }

    public int Port { get; }

    /// <summary>The OpenAI-compatible base URL the server's gateway is pointed at.</summary>
    public string BaseUrl => $"http://127.0.0.1:{Port}/v1";

    public IReadOnlyCollection<StubRequest> Requests => _requests.ToArray();

    /// <summary>
    /// Makes the next model call that is offered tools answer with this one tool call instead of text. The call after it, which carries
    /// the tool result, gets the normal reply. One-shot: a test queues one call per tool call it expects.
    /// </summary>
    /// <summary>Queues one tool call. With <paramref name="whenPromptContains"/> only a request whose last user message holds that text takes it, so tests that run in parallel on their own agents never take each other's call.</summary>
    public void QueueToolCall(string name, string argumentsJson, string? whenPromptContains = null) => _toolCalls.Enqueue((name, argumentsJson, whenPromptContains));

    private const char _bodyMarkerPrefix = '\u0001';
    private const char _factoryPrefix = '\u0002';
    private readonly ConcurrentDictionary<string, Func<string, string>> _argumentFactories = new();

    /// <summary>
    /// Queues one tool call whose arguments are built when the model is asked, from the whole request body: for a call that needs a value an earlier tool
    /// result holds (a commit id the agent just made). Otherwise like <see cref="QueueToolCall"/>.
    /// </summary>
    public void QueueToolCallWithArguments(string name, Func<string, string> argumentsFromRequestBody, string? whenPromptContains = null)
    {
        var key = Guid.NewGuid().ToString("N");
        _argumentFactories[key] = argumentsFromRequestBody;
        _toolCalls.Enqueue((name, _factoryPrefix + key, whenPromptContains));
    }

    /// <summary>Queues one tool call for the request whose whole body (every message, not only the last user one) holds <paramref name="whenRequestContains"/>; for a context section that is not in the last message.</summary>
    public void QueueToolCallWhenRequestContains(string name, string argumentsJson, string whenRequestContains) =>
        _toolCalls.Enqueue((name, argumentsJson, _bodyMarkerPrefix + whenRequestContains));

    private bool TryTakeToolCall(string lastUser, string body, out (string Name, string ArgumentsJson, string? WhenPromptContains) call)
    {
        lock (_toolGate)
        {
            var all = _toolCalls.ToArray();
            var index = Array.FindIndex(all, c => c.WhenPromptContains is null
                || (c.WhenPromptContains[0] == _bodyMarkerPrefix
                    ? body.Contains(c.WhenPromptContains[1..], StringComparison.Ordinal)
                    : lastUser.Contains(c.WhenPromptContains, StringComparison.Ordinal)));
            if (index < 0)
            {
                call = default;
                return false;
            }

            call = all[index];
            while (_toolCalls.TryDequeue(out _))
            {
            }

            for (var i = 0; i < all.Length; i++)
            {
                if (i != index)
                {
                    _toolCalls.Enqueue(all[i]);
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Scripts the model for one task: when the last user message contains <paramref name="marker"/>, the reply is
    /// <paramref name="reply"/>. This is how an acceptance test plays "the model decided to fix the bug" while the server, gateway
    /// and wire stay real. Markers are unique per test, so parallel tests sharing the model do not cross.
    /// </summary>
    public void AddScript(string marker, string reply) => _scripts[marker] = reply;

    /// <summary>Starts the stub. <paramref name="port"/> 0 takes a free port; the fresh-install proof (tests/Bazaar.InstallProof) fixes it because the installed host is configured before the stub runs.</summary>
    public static async Task<StubModelServer> StartAsync(int port = 0)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        var app = builder.Build();
        var holder = new StubModelServer[1];

        app.MapPost("/v1/chat/completions", async (HttpContext http) =>
        {
            using var doc = await JsonDocument.ParseAsync(http.Request.Body);
            var lastUser = "";
            if (doc.RootElement.TryGetProperty("messages", out var messages))
            {
                foreach (var m in messages.EnumerateArray())
                {
                    if (m.TryGetProperty("role", out var role) && role.GetString() == "user" && m.TryGetProperty("content", out var c))
                    {
                        lastUser = c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : c.ToString();
                    }
                }
            }

            holder[0]._requests.Enqueue(new StubRequest(http.Request.Headers.Authorization.ToString(), doc.RootElement.GetRawText(), lastUser));
            var body = doc.RootElement.GetRawText();
            var offeredTools = doc.RootElement.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Array && tools.GetArrayLength() > 0;
            if (offeredTools && holder[0].TryTakeToolCall(lastUser, body, out var call))
            {
                http.Response.ContentType = "text/event-stream";
                await WriteAsync(http, new { model = Model, choices = new[] { new { delta = new { tool_calls = new[] { new { index = 0, id = "call_stub_1", type = "function", function = new { name = call.Name, arguments = holder[0].ResolveArguments(call.ArgumentsJson, body) } } } }, finish_reason = (string?)null } } });
                await WriteAsync(http, new { model = Model, choices = new[] { new { delta = new { content = (string?)null }, finish_reason = "tool_calls" } } });
                await WriteAsync(http, new { model = Model, choices = Array.Empty<object>(), usage = new { prompt_tokens = 12, completion_tokens = 7, total_tokens = 19 } });
                await http.Response.WriteAsync("data: [DONE]\n\n");
                return;
            }

            var reply = holder[0].ScriptedReply(lastUser) ?? ReplyPrefix + lastUser;

            http.Response.ContentType = "text/event-stream";
            await WriteAsync(http, new { model = Model, choices = new[] { new { delta = new { content = reply }, finish_reason = (string?)null } } });
            await WriteAsync(http, new { model = Model, choices = new[] { new { delta = new { content = (string?)null }, finish_reason = "stop" } } });
            await WriteAsync(http, new { model = Model, choices = Array.Empty<object>(), usage = new { prompt_tokens = 12, completion_tokens = 7, total_tokens = 19 } });
            await http.Response.WriteAsync("data: [DONE]\n\n");
        });

        await app.StartAsync();
        var address = app.Urls.First();
        var stub = new StubModelServer(app, new Uri(address).Port);
        holder[0] = stub;
        return stub;
    }

    private string ResolveArguments(string argumentsJson, string body) =>
        argumentsJson.Length > 0 && argumentsJson[0] == _factoryPrefix && _argumentFactories.TryRemove(argumentsJson[1..], out var factory) ? factory(body) : argumentsJson;

    // When several markers occur in the text (a backread holds older lines), the one that occurs last decides: it belongs to the newest line.
    private string? ScriptedReply(string lastUser) =>
        _scripts.Where(kv => lastUser.Contains(kv.Key, StringComparison.Ordinal))
            .OrderByDescending(kv => lastUser.LastIndexOf(kv.Key, StringComparison.Ordinal))
            .Select(kv => kv.Value)
            .FirstOrDefault();

    private static async Task WriteAsync(HttpContext http, object chunk)
    {
        var json = JsonSerializer.Serialize(chunk);
        await http.Response.Body.WriteAsync(Encoding.UTF8.GetBytes($"data: {json}\n\n"));
        await http.Response.Body.FlushAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

/// <summary>One call the agent made to the stub model.</summary>
public sealed record StubRequest(string Authorization, string Body, string LastUserMessage);
