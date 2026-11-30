namespace Bazaar.Server.Agents.Turns;

/// <summary>
/// Reads the operator's cap on one turn's final reply in bytes (doc 06 setting <c>runtime.turn_post_max_bytes</c>). Returns
/// null when no value can be read, so the runner falls back to <see cref="TurnRunnerOptions.MaxPostBytes"/>.
/// </summary>
public interface ITurnPostLimitSource
{
    /// <summary>The cap in UTF-8 bytes, or null when the setting cannot be read.</summary>
    ValueTask<int?> ReadMaxPostBytesAsync(CancellationToken ct);
}
