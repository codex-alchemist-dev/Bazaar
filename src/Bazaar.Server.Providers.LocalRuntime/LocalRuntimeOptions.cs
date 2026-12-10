using Bazaar.Server.Gateway.Policy;
using Bazaar.Server.Secrets;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Gateway.LocalRuntime;

/// <summary>
/// Operator settings for a local model runtime (Ollama, LM Studio, llama.cpp, vLLM) as a model source
/// (docs/design/05-model-gateway.md, "Local runtime source"). Off by default. <c>ApiKey</c> is optional: a secret reference
/// (<c>secret://bazaar/providers/local-runtime/key</c>, or a legacy <c>env:NAME</c> or <c>file:PATH</c>), never the key itself.
/// When it is unset the call carries no Authorization header.
/// </summary>
public sealed class LocalRuntimeOptions
{
    public const string SectionName = "Bazaar:Gateway:LocalRuntime";

    /// <summary>When false the provider, its routes and any key are not registered and no secret is read.</summary>
    public bool Enabled { get; set; }

    /// <summary>The OpenAI-compatible base URL, for example <c>http://127.0.0.1:8081/v1</c>. Required when enabled.</summary>
    public string BaseUrl { get; set; } = "";

    /// <summary>Optional secret reference for the runtime's key. Empty means no Authorization header (auth <c>none</c>).</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>
    /// The model ids this source serves. Required when enabled. Each one gets a route with the same name as the model id and that
    /// model as its only member.
    /// </summary>
    public List<string> Models { get; set; } = [];

    /// <summary>Most calls in flight at once. One local model on one CPU or GPU serves one call at a time well.</summary>
    public int MaxConcurrency { get; set; } = 1;

    /// <summary>Overall time limit for one call, in seconds. A small model on a CPU generates a few tokens per second.</summary>
    public int TimeoutSeconds { get; set; } = 900;

    /// <summary>True when a key reference is configured, so calls carry an Authorization header.</summary>
    public bool HasApiKey => !string.IsNullOrWhiteSpace(ApiKey);

    /// <summary>The configured model ids, trimmed and without repeats.</summary>
    public IReadOnlyList<string> EffectiveModels() =>
        Models
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Select(m => m.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
}

/// <summary>Checks the local runtime options at start. Each failure names its configuration key and never echoes a secret value.</summary>
public sealed class LocalRuntimeOptionsValidator : IValidateOptions<LocalRuntimeOptions>
{
    public ValidateOptionsResult Validate(string? name, LocalRuntimeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        var section = LocalRuntimeOptions.SectionName;
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.BaseUrl))
        {
            failures.Add($"{section}:BaseUrl is required when {section}:Enabled is true.");
        }
        else if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            failures.Add($"{section}:BaseUrl must be an absolute http or https URL.");
        }
        else if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            failures.Add($"{section}:BaseUrl must not carry credentials; put the key in {section}:ApiKey.");
        }

        if (options.HasApiKey && !IsSecretReference(options.ApiKey))
        {
            failures.Add($"{section}:ApiKey must be a secret reference (secret://bazaar/providers/local-runtime/key, or a legacy env:NAME or file:PATH that is imported into the store once); a literal key is refused and not shown.");
        }

        var models = options.EffectiveModels();
        if (models.Count == 0)
        {
            failures.Add($"{section}:Models must list at least one model id.");
        }

        foreach (var model in models)
        {
            // The model id is also the route name, so it must pass both rules. Neither accepts the auto family.
            if (!ModelRef.TryParse($"{LocalRuntimeProvider.ProviderId}:{model}", out _) || !RouteNames.IsValid(model))
            {
                failures.Add($"{section}:Models entry '{model}' is not a usable model id and route name.");
            }
        }

        if (options.MaxConcurrency < 1)
        {
            failures.Add($"{section}:MaxConcurrency must be at least 1.");
        }

        if (options.TimeoutSeconds is < 1 or > 3600)
        {
            failures.Add($"{section}:TimeoutSeconds must be between 1 and 3600.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    // Same rule as AnthropicDirectOptionsValidator: a store reference or a legacy env: or file: reference.
    private static bool IsSecretReference(string text) =>
        text.StartsWith("secret://bazaar/", StringComparison.Ordinal)
        || ProviderKeyReference.IsLegacyReference(text);
}
