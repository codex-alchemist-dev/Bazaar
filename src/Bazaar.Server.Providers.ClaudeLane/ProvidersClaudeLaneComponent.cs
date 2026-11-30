using Bazaar.Server.Gateway.ClaudeLane;
using Bazaar.Server.MemberRoster;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Providers.ClaudeCode;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Providers.ClaudeLane;

/// <summary>The providers-claude-lane component (Provider). It registers no services yet; the feature's services are added here as they land.</summary>
public sealed class ProvidersClaudeLaneComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "providers-claude-lane",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["member-roster"],
        Provides: ["gateway:provider:claude-lane"],
        Description: "Placeholder provider for the Claude lane, which routes between the owner's Anthropic key and FreeLLMAPI; registers no services yet.",
        Tags: ["ai-gateway", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        // Doc 91 rule T5: the Claude Code lane in login mode counts the install's humans from the member roster when one is present.
        services.TryAddSingleton<IClaudeCodeHumanSource>(sp =>
            sp.GetService<IMemberRowSource>() is { } rows
                ? new MemberRosterHumanSource(rows)
                : throw new InvalidOperationException("No member roster is installed, so the Claude Code lane cannot count humans (doc 91 rule T5)."));
    }
}
