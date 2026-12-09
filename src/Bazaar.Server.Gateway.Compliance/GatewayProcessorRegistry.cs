using Bazaar.Server.Compliance;
using Bazaar.Server.Gateway.Adapters;

namespace Bazaar.Server.Gateway.Compliance;

/// <summary>
/// The processors that receive model-call data (docs 05 and 32 section 9), derived from the model adapters that installed components registered
/// with the gateway (<see cref="ModelAdapterRegistration"/>). A disabled component registers nothing, so it is not listed. Only the wire name,
/// a fixed display name and a fixed purpose are read: never a provider row, base URL, key or header, so nothing here can carry a credential.
/// <see cref="IsConfigured"/> is true only when at least one adapter is registered.
/// </summary>
public sealed class GatewayProcessorRegistry : IProcessorRegistry
{
    /// <summary>
    /// The retention category of what a model call carries: prompts are built from conversation content, whose category is <c>gc_log</c>
    /// (the data inventory and retention ids). Aligned by hand until the inventory names a prompt-content category; see the module report.
    /// </summary>
    public const string PromptCategory = "gc_log";

    private static readonly IReadOnlyDictionary<string, string> _displayNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["openai_chat"] = "OpenAI-compatible chat endpoints",
        ["anthropic_messages"] = "Anthropic Messages endpoints",
        ["gemini_generate_content"] = "Gemini generateContent endpoints",
        ["claude_code_cli"] = "Claude Code CLI",
    };

    /// <summary>Builds the list from the registered adapters.</summary>
    public GatewayProcessorRegistry(IEnumerable<ModelAdapterRegistration> registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        Processors =
        [
            .. registrations.Select(r => r.WireName).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Select(w => new ProcessorEntry(
                    _displayNames.GetValueOrDefault(w, w),
                    $"Model calls over the {w} wire family, to the upstreams the operator configured",
                    [PromptCategory])),
        ];
    }

    /// <inheritdoc />
    public bool IsConfigured => Processors.Count > 0;

    /// <inheritdoc />
    public IReadOnlyList<ProcessorEntry> Processors { get; }
}
