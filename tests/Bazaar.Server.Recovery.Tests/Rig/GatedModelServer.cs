using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Recovery.Tests.Rig;

/// <summary>
/// An OpenAI-compatible stub model with one extra power: the first request whose last user message holds a marker is held open
/// until the test releases it or the caller goes away. The rig kills the host while that request is held, which is how a
/// turn is stopped in the middle of its model call. Requests after the first one for a marker are answered at once.
/// </summary>
public sealed class GatedModelServer : IAsyncDisposable
{
    public const string Model = "stub-model";
    public const string ReplyPrefix = "Stub agent reply: ";

    private readonly WebApplication _app;
    private readonly ConcurrentQueue<string> _requests = new();
    private readonly ConcurrentDictionary<string, Gate> _gates = new();

    private sealed class Gate
    {
        public readonly TaskCompletionSource Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Taken;
    }

    private GatedModelServer(WebApplication app, int port)
    {
        _app = app;
        Port = port;
    }

    public int Port { get; }

    public string BaseUrl => $"http://127.0.0.1:{Port}/v1";

    /// <summary>The last user message of every model call received, in arrival order.</summary>
    public IReadOnlyList<string> Requests => [.. _requests];

    public int CallsFor(string marker) => _requests.Count(r => r.Contains(marker, StringComparison.Ordinal));

    /// <summary>Holds the first model call whose last user message contains <paramref name="marker"/>.</summary>
    public void HoldFirstCall(string marker) => _gates[marker] = new Gate();

    /// <summary>Completes when the held call for the marker has arrived at the stub.</summary>
    public Task WaitUntilHeldAsync(string marker, CancellationToken ct) => _gates[marker].Held.Task.WaitAsync(ct);

    public void Release(string marker) => _gates[marker].Release.TrySetResult();

    public static async Task<GatedModelServer> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var holder = new GatedModelServer[1];

        app.MapPost("/v1/chat/completions", async (HttpContext http) =>
        {
            using var doc = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted);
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

            var self = holder[0];
            self._requests.Enqueue(lastUser);
            foreach (var (marker, gate) in self._gates)
            {
                if (lastUser.Contains(marker, StringComparison.Ordinal) && Interlocked.Increment(ref gate.Taken) == 1)
                {
                    gate.Held.TrySetResult();
                    try
                    {
                        await gate.Release.Task.WaitAsync(http.RequestAborted);
                    }
                    catch (OperationCanceledException)
                    {
                        return; // The host was killed; nobody is listening.
                    }
                }
            }

            http.Response.ContentType = "text/event-stream";
            await WriteAsync(http, new { model = Model, choices = new[] { new { delta = new { content = ReplyPrefix + lastUser }, finish_reason = (string?)null } } });
            await WriteAsync(http, new { model = Model, choices = new[] { new { delta = new { content = (string?)null }, finish_reason = "stop" } } });
            await WriteAsync(http, new { model = Model, choices = Array.Empty<object>(), usage = new { prompt_tokens = 12, completion_tokens = 7, total_tokens = 19 } });
            await http.Response.WriteAsync("data: [DONE]\n\n");
        });

        await app.StartAsync();
        var stub = new GatedModelServer(app, new Uri(app.Urls.First()).Port);
        holder[0] = stub;
        return stub;
    }

    private static async Task WriteAsync(HttpContext http, object chunk)
    {
        var json = JsonSerializer.Serialize(chunk);
        await http.Response.Body.WriteAsync(Encoding.UTF8.GetBytes($"data: {json}\n\n"));
        await http.Response.Body.FlushAsync();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var gate in _gates.Values) gate.Release.TrySetResult();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
