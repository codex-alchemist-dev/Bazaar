using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents.Turns.Context;

namespace Bazaar.Server.Agents.Turns.ToolResults;

/// <summary>
/// Compacts a turn's history in place (doc 17, tool-result pipeline: compaction trigger and overflow retry). Compaction starts
/// when the estimated prompt reaches <see cref="ToolResultPipelineOptions.TriggerTokens"/>. It keeps the newest
/// <see cref="ToolResultPipelineOptions.KeepRecentFraction"/> of the history verbatim and clears the tool results older than that.
/// Only tool results are cleared; the context the turn started with, the model's own messages and their tool calls stay, so a call
/// and its answer never separate and the message order the gateway sees stays valid. It is pure and deterministic, so a resumed
/// turn compacts to the same history. Taint lives on the session, not in the text, so compaction cannot drop it (doc 06).
/// </summary>
/// <remarks>Summarising the cleared history needs a model call and is not part of this step; clearing is the first stage the spec names.</remarks>
public static class HistoryCompactor
{
    /// <summary>What a cleared tool result reads as. The model can run the call again if it needs the content.</summary>
    public const string ClearedText = "[Old tool result cleared to save context. Run the tool again if you need it.]";

    /// <summary>The estimated tokens of a whole history.</summary>
    public static long EstimateTokens(IReadOnlyList<ModelMessage> messages, ITokenEstimator estimator)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(estimator);
        long total = 0;
        foreach (var message in messages)
            total += MessageTokens(message, estimator);
        return total;
    }

    /// <summary>Whether the history has reached the compaction trigger.</summary>
    public static bool NeedsCompaction(IReadOnlyList<ModelMessage> messages, ToolResultPipelineOptions options, ITokenEstimator estimator) =>
        EstimateTokens(messages, estimator) >= options.TriggerTokens;

    /// <summary>
    /// Clears the tool results that are older than the newest <see cref="ToolResultPipelineOptions.KeepRecentFraction"/> of the
    /// history. Returns how many results it cleared; 0 means nothing could be freed.
    /// </summary>
    public static int Compact(List<ModelMessage> messages, ToolResultPipelineOptions options, ITokenEstimator estimator)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(estimator);

        var sizes = new long[messages.Count];
        long total = 0;
        for (var i = 0; i < messages.Count; i++)
        {
            sizes[i] = MessageTokens(messages[i], estimator);
            total += sizes[i];
        }

        var keep = (long)Math.Ceiling(total * options.KeepRecentFraction);
        long kept = 0;
        var boundary = messages.Count;
        while (boundary > 0 && kept < keep)
        {
            boundary--;
            kept += sizes[boundary];
        }

        var cleared = 0;
        for (var i = 0; i < boundary; i++)
        {
            var message = messages[i];
            if (message.Role != ModelRole.Tool || message.Text == ClearedText)
                continue;
            messages[i] = message with { Text = ClearedText };
            cleared++;
        }

        return cleared;
    }

    private static long MessageTokens(ModelMessage message, ITokenEstimator estimator)
    {
        var tokens = (long)estimator.Estimate(message.Text);
        if (message.ToolCalls is { } calls)
        {
            foreach (var call in calls)
                tokens += estimator.Estimate(call.Name) + estimator.Estimate(call.ArgumentsJson);
        }

        return tokens;
    }
}
