using Bazaar.Degradation;
using Bazaar.Sanitization;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Lucky;

/// <summary>
/// The I'm Feeling Lucky module (docs/design/26-fun-systems.md, section 6). Settings come from <c>Bazaar:Lucky</c>, validated
/// once. The controller is a singleton and uses the shared sanitizer, which the host supplies.
/// </summary>
public sealed class LuckyComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "lucky",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:lucky"],
        SoftDependsOn: ["sanitization"],
        Description: "The I'm Feeling Lucky module: a timed owner-started brainstorm where opted-in agents record ideas and the owner marks some for cards.",
        Tags: ["agents", "chat"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        var luckySettings = configuration.GetSection("Bazaar:Lucky").Get<LuckySettings>() ?? new LuckySettings();
        luckySettings.Validate();
        services.TryAddSingleton(luckySettings);
        // Without the sanitization module no idea can be checked for secrets, so every idea is quarantined, never kept.
        services.AddDegradationNeed("lucky", "idea-sanitizing", typeof(ITextSanitizer));
        services.TryAddSingleton(sp => new LuckyController(
            sp.GetRequiredService<LuckySettings>(),
            sp.GetOptional<ITextSanitizer>("lucky", "idea-sanitizing") ?? QuarantineAllSanitizer.Instance));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<LuckyStartService>();
        services.TryAddSingleton<LuckyIdeaService>();
        services.AddSingleton<IWireRequestHandler>(sp => new LuckyStartWireHandler(
            sp.GetRequiredService<LuckyStartService>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IWireRequestHandler>(sp => new LuckyIdeaWireHandler(
            sp.GetRequiredService<LuckyIdeaService>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IWireRequestHandler>(sp => new LuckyMarkWireHandler(sp.GetRequiredService<LuckyIdeaService>()));
        services.AddSingleton<IWireRequestHandler>(sp => new LuckyOptInWireHandler(sp.GetRequiredService<ILuckyOptInStore>()));
    }
}

/// <summary>The stand-in when no sanitizer is installed: it reports a secret in every text, so Lucky quarantines every idea.</summary>
internal sealed class QuarantineAllSanitizer : ITextSanitizer
{
    internal static QuarantineAllSanitizer Instance { get; } = new();

    public SanitizedText Sanitize(string text, SensitiveTerms terms) =>
        new(string.Empty, [new Redaction(RedactionKind.Secret, 1)]);
}
