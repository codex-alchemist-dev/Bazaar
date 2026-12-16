using Bazaar.Degradation;
using Bazaar.Server.Gateway;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.CodingReview.Reviewer;

/// <summary>
/// Binds the reviewer model directory, the reviewer session and the result sink of the review (docs/design/17, "Reviewer session and result sink"
/// [PROPOSED]), so the <c>review</c> tool runs end to end: a reviewer agent reads the context, answers with a verdict, the report is posted to the card's
/// chat and an approval sets the card's reviewer-approval flag. Off nothing: with the module in the distribution it replaces the harness stand-ins.
/// </summary>
public sealed class CodingReviewReviewerComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "coding-review-reviewer",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["coding-review", "coding-review-sources", "coding-runner", "agent-turns", "kanban", "gateway"],
        Provides: ["feature:coding-review-reviewer"],
        Description: "Runs the code reviewer as an agent with no tools and posts its review to the card's chat.",
        Tags: ["coding", "agents"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddDegradationNeed(Manifest.Id, "reviewer-session", typeof(IModelGateway), typeof(Bazaar.Server.CodingRunner.ICodingAgentModels));
        var options = ReviewerOptions.From(configuration);
        services.TryAddSingleton(options);
        services.TryAddSingleton(sp => new ReviewerAgentSource(sp, sp.GetRequiredService<ReviewerOptions>()));
        // Replace, not TryAdd: the harness host registers "unavailable" stand-ins for these ports, and which module registers first must not matter.
        services.Replace(ServiceDescriptor.Singleton<IReviewModelDirectory>(sp =>
            new ConfiguredReviewModelDirectory(sp.GetRequiredService<Bazaar.Server.CodingRunner.ICodingAgentModels>(), sp.GetRequiredService<ReviewerOptions>())));
        services.Replace(ServiceDescriptor.Singleton<IReviewerSession>(sp =>
            new GatewayReviewerSession(sp.GetRequiredService<Bazaar.Server.Gateway.IModelGateway>(), sp.GetRequiredService<ReviewerAgentSource>(), sp.GetRequiredService<ReviewerOptions>(), sp)));
        services.Replace(ServiceDescriptor.Singleton<IReviewResultSink>(sp =>
            new GcReviewResultSink(sp, sp.GetRequiredService<ReviewerAgentSource>(), sp.GetService<Microsoft.Extensions.Logging.ILogger<GcReviewResultSink>>(), sp.GetRequiredService<ReviewerOptions>())));
    }
}
