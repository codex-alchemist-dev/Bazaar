namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>A real model server on loopback that the host's gateway is pointed at in place of <see cref="StubModelServer"/>.</summary>
public sealed record LiveModelTarget(string BaseUrl, string ModelId, bool ThroughLocalRuntime = false)
{
    /// <summary>Set to <c>local</c> to reach the model through the <c>local-runtime</c> gateway source (usage source label <c>local</c>) instead of the FreeLLMAPI source.</summary>
    public const string SourceVariable = "BAZAAR_E2E_LIVE_MODEL_SOURCE";

    /// <summary>The environment variable that selects a live model: <c>&lt;base url&gt;|&lt;model id&gt;</c>.</summary>
    public const string Variable = "BAZAAR_E2E_LIVE_MODEL";

    /// <summary>Reads <see cref="Variable"/>; null when unset, so every other run keeps the scripted stub. A non-loopback URL is refused: this harness never sends test prompts off the box.</summary>
    public static LiveModelTarget? FromEnvironment()
    {
        var raw = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var parts = raw.Split('|', 2);
        if (parts.Length != 2 || !Uri.TryCreate(parts[0], UriKind.Absolute, out var uri) || !uri.IsLoopback)
        {
            throw new InvalidOperationException($"{Variable} must be '<loopback base url>|<model id>'.");
        }

        return new LiveModelTarget(parts[0].TrimEnd('/'), parts[1], string.Equals(Environment.GetEnvironmentVariable(SourceVariable), "local", StringComparison.OrdinalIgnoreCase));
    }
}
