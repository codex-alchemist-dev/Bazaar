namespace Bazaar.Server.Providers.Common;

/// <summary>
/// Recognises an upstream "the prompt does not fit the context window" error (doc 17, tool-result pipeline: overflow retry). Linked
/// into each model adapter, so the adapters share one rule and no public API is added. An adapter that sees one reports the stable
/// failure code <see cref="FailureCode"/>, and the turn runner compacts once and retries once.
/// </summary>
internal static class ContextOverflowText
{
    /// <summary>The gateway failure code the runner reacts to (<c>ModelFailureCodes.ContextOverflow</c> in the agent runtime).</summary>
    public const string FailureCode = "context_overflow";

    private static readonly string[] _phrases =
    [
        "context_length_exceeded",
        "prompt is too long",
        "maximum context length",
        "context window",
        "context length",
        "too many tokens",
        "input token count",
        "exceeds the maximum number of tokens",
        "request too large",
    ];

    /// <summary>True for an HTTP 413, or a 400 or 422 whose code or message names a context limit. Never true for 429 or 5xx.</summary>
    public static bool IsOverflow(int status, params string?[] texts)
    {
        if (status == 413)
            return true;
        if (status is not (400 or 422))
            return false;
        foreach (var text in texts)
        {
            if (string.IsNullOrEmpty(text))
                continue;
            foreach (var phrase in _phrases)
            {
                if (text.Contains(phrase, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    /// <summary>The same test for an error that arrived inside a stream, where the HTTP status was 200: only the text decides.</summary>
    public static bool IsOverflowInStream(params string?[] texts) => IsOverflow(400, texts);
}
