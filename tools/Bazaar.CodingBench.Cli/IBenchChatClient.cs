using System.Text.Json.Nodes;

namespace Bazaar.CodingBench.Cli;

/// <summary>One tool call the model asked for.</summary>
internal sealed record BenchToolCall(string Id, string Name, string ArgumentsJson);

/// <summary>One model reply: text and/or tool calls, with token usage.</summary>
internal sealed record BenchChatReply(string? Text, IReadOnlyList<BenchToolCall> ToolCalls, long InputTokens, long OutputTokens);

/// <summary>The model seam of the benchmark: an OpenAI-style chat with tools. Tests script it; the CLI points it at an endpoint.</summary>
internal interface IBenchChatClient
{
    /// <param name="model">The model name.</param>
    /// <param name="messages">OpenAI-format messages (system, user, assistant with tool_calls, tool).</param>
    /// <param name="tools">OpenAI-format tool definitions.</param>
    /// <param name="seed">Sampling seed, where the endpoint supports one.</param>
    Task<BenchChatReply> CompleteAsync(string model, JsonArray messages, JsonArray tools, int seed, CancellationToken ct);
}
