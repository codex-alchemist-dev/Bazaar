namespace Bazaar.Server.CodingRunner.ToolResults;

/// <summary>
/// Replaces an over-size tool result with a preview and a recoverable path (doc 17, tool-result pipeline). It never loses data: when it
/// cannot spill, it returns the result unchanged.
/// </summary>
public interface IToolResultSpiller
{
    /// <summary>
    /// Returns what the model should see for <paramref name="output"/>: the same text when it is within the cap or cannot be spilled,
    /// otherwise a JSON object with the byte count, the worktree-relative spill path and a head and tail preview.
    /// </summary>
    ValueTask<string> ApplyAsync(CodingToolCall toolCall, Guid? callId, string output, CancellationToken cancellationToken);
}
