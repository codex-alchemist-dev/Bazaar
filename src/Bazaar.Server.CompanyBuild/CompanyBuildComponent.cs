using Bazaar.Server.CompanyBuild.Abstractions;
using Bazaar.Server.CompanyBuild.Settings;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Cdax.Setup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.CompanyBuild;

/// <summary>
/// The company-build module. It composes a company's modules through the kernel graph and runs the build with bounded retries.
/// It has no hard dependencies and sits outside Bazaar.Server, so the server never gains build code.
/// </summary>
public sealed class CompanyBuildComponent : ICdaxModule
{
    public ComponentManifest Manifest { get; } = new(
        Id: "company-build",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["company-build:composer", "company-build:runner"],
        Description: "Composes and runs company module rebuilds.",
        Tags: ["build", "optional"]);

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        // The composer and runner are stateless statics. Only the operator settings are registered.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, CompanyBuildSettingContribution>());

        CompanyBuildHostOptions.Register(services, configuration);

        // The setup verifier collects ISetupVerificationCheck services as replacements for its placeholders. This is the server.identity
        // check. It needs the company's output folder and the server's identity, which the host supplies; without them it reports
        // not evaluated, never green.
        services.AddSingleton<ISetupVerificationCheck>(sp =>
            sp.GetService<CompanyBuildOutputLayout>() is { } layout && sp.GetService<IServerIdentitySource>() is { } identity
                ? new ServerIdentityCheck(layout, identity)
                : (ISetupVerificationCheck)new UnconfiguredServerIdentityCheck());
    }
}
