using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bazaar.CodingBench.Cli;

/// <summary>Talks to any OpenAI-compatible <c>/chat/completions</c> endpoint (a local runtime or a gateway).</summary>
internal sealed class OpenAiChatClient : IBenchChatClient
{
    private readonly HttpClient _http;
    private readonly Uri _url;

    public OpenAiChatClient(HttpClient http, string baseUrl, string? apiKey)
    {
        _http = http;
        _url = new Uri(baseUrl.TrimEnd('/') + "/chat/completions");
        if (!string.IsNullOrEmpty(apiKey))
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
    }

    public async Task<BenchChatReply> CompleteAsync(string model, JsonArray messages, JsonArray tools, int seed, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = JsonNode.Parse(messages.ToJsonString()),
            ["tools"] = JsonNode.Parse(tools.ToJsonString()),
            ["temperature"] = 0,
            ["seed"] = seed,
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, _url) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        using var response = await _http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"The model endpoint answered {(int)response.StatusCode}: {Truncate(text, 400)}");
        }

        var root = JsonNode.Parse(text)!;
        var message = root["choices"]?[0]?["message"] ?? throw new InvalidDataException("The reply has no choices[0].message.");
        var calls = new List<BenchToolCall>();
        if (message["tool_calls"] is JsonArray array)
        {
            foreach (var call in array)
            {
                var function = call?["function"];
                var name = function?["name"]?.GetValue<string>();
                if (name is null)
                {
                    continue;
                }

                // Some servers return arguments as an object instead of a JSON string.
                var args = function!["arguments"];
                var argsJson = args is JsonValue v && v.TryGetValue<string>(out var s) ? s : args?.ToJsonString() ?? "{}";
                calls.Add(new BenchToolCall(call!["id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N"), name, argsJson));
            }
        }

        var usage = root["usage"];
        return new BenchChatReply(
            message["content"]?.GetValue<string>(),
            calls,
            usage?["prompt_tokens"]?.GetValue<long>() ?? 0,
            usage?["completion_tokens"]?.GetValue<long>() ?? 0);
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max] + "...";
}
