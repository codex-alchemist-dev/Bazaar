using Bazaar.Server.Gateway.Policy;
using Bazaar.Server.Secrets;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Gateway.FreeLlmApi;

/// <summary>
/// Operator settings for FreeLLMAPI as the first-class model source (docs/design/05-model-gateway.md). Off by default.
/// <c>ApiKey</c> is a secret store reference (<c>secret://bazaar/providers/freellmapi/key</c>, doc 14), never the key itself. A legacy <c>env:NAME</c> or <c>file:PATH</c> is imported into the store once.
/// </summary>
public sealed class FreeLlmApiOptions
{
    public const string SectionName = "Bazaar:Gateway:FreeLlmApi";

    /// <summary>When false the provider, route and key are not registered and no secret is read.</summary>
    public bool Enabled { get; set; }

    /// <summary>OpenAI-compatible base URL, for example <c>http://127.0.0.1:3001/v1</c>. Required when enabled.</summary>
    public string BaseUrl { get; set; } = "";

    /// <summary>Secret store reference for the unified <c>freellmapi-</c> key. A legacy <c>env:NAME</c> or <c>file:PATH</c> is imported once.</summary>
    public string ApiKey { get; set; } = ProviderKeyReference.For("freellmapi");

    /// <summary>The upstream model id sent with each call. Must be a concrete id (see <see cref="FreeLlmApiOptionsValidator"/>).</summary>
    public string DefaultModel { get; set; } = "auto";

    /// <summary>The route that points at FreeLLMAPI. The responder's default route is <c>agent-default</c>.</summary>
    public string RouteName { get; set; } = "agent-default";

    /// <summary>Overall time limit for one upstream call, headers and body.</summary>
    public int TimeoutSeconds { get; set; } = 120;

    /// <summary>Managed sidecar settings. When <c>Sidecar:Managed</c> is true, the host runs FreeLLMAPI itself.</summary>
    public FreeLlmApiSidecarOptions Sidecar { get; set; } = new();

    /// <summary>The concrete upstream model a managed sidecar uses when none is configured. Never the placeholder <c>auto</c>.</summary>
    public const string ManagedDefaultModel = "groq/llama-3.3-70b";

    /// <summary>
    /// Applies the managed-sidecar rules. The sidecar owns the key: <c>ApiKey</c> is always the unified-key file it writes, and
    /// any configured value is replaced. A placeholder or empty <c>DefaultModel</c> becomes <see cref="ManagedDefaultModel"/>.
    /// The base URL stays operator-configurable, defaulting to loopback. Does nothing when the sidecar is not managed.
    /// </summary>
    public void ApplyManagedSidecarDefaults()
    {
        if (!Sidecar.Managed)
        {
            return;
        }

        Enabled = true;
        if (string.IsNullOrWhiteSpace(BaseUrl))
        {
            BaseUrl = $"http://{FreeLlmApiSidecarOptions.BindHost}:{Sidecar.Port}/v1";
        }

        ApiKey = Sidecar.UnifiedKeyReference;
        if (string.IsNullOrWhiteSpace(DefaultModel) || DefaultModel == "auto")
        {
            DefaultModel = ManagedDefaultModel;
        }
    }
}

/// <summary>Checks the FreeLLMAPI options at start. Each failure names its configuration key and never echoes a value.</summary>
public sealed class FreeLlmApiOptionsValidator : IValidateOptions<FreeLlmApiOptions>
{
    private const string _envPrefix = "env:";
    private const string _filePrefix = "file:";

    public ValidateOptionsResult Validate(string? name, FreeLlmApiOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        var section = FreeLlmApiOptions.SectionName;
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

        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            failures.Add($"{section}:ApiKey is required; use a secret reference such as {ProviderKeyReference.For("freellmapi")}.");
        }
        else if (!IsSecretReference(options.ApiKey))
        {
            failures.Add($"{section}:ApiKey must be a secret reference (secret://bazaar/providers/freellmapi/key, or a legacy env:NAME or file:PATH that is imported into the store once); a literal key is refused and not shown.");
        }

        if (string.IsNullOrWhiteSpace(options.DefaultModel))
        {
            failures.Add($"{section}:DefaultModel is required.");
        }
        else if (!ModelRef.TryParse($"{FreeLlmApiProvider.ProviderId}:{options.DefaultModel}", out _))
        {
            // ModelRef refuses the global auto family, so a bare "auto" cannot be named in an agent policy. Fail at start, not per call.
            failures.Add($"{section}:DefaultModel '{options.DefaultModel}' is not a usable model id: Bazaar policy refuses the auto family. Set a concrete FreeLLMAPI model id.");
        }

        if (!RouteNames.IsValid(options.RouteName))
        {
            failures.Add($"{section}:RouteName '{options.RouteName}' is not a valid route name.");
        }

        if (options.TimeoutSeconds is < 1 or > 3600)
        {
            failures.Add($"{section}:TimeoutSeconds must be between 1 and 3600.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    /// <summary>True for an <c>env:NAME</c> or <c>file:PATH</c> reference. A literal key is never a reference.</summary>
    internal static bool IsSecretReference(string text) =>
        ProviderKeyReference.IsStoreReference(text)
        || (text.StartsWith(_envPrefix, StringComparison.Ordinal) && text.Length > _envPrefix.Length)
        || (text.StartsWith(_filePrefix, StringComparison.Ordinal) && text.Length > _filePrefix.Length);
}
