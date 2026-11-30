using System.Diagnostics;
using Bazaar.Server.ExportFramework;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Export.Xlsx;

/// <summary>
/// The <c>xlsx.table</c> provider as a module (doc 76 section 5.1): kind provider, provides <c>export:xlsx.table</c>. It adds one
/// <see cref="IExportProvider"/> to the registry; the framework names no format. Optional and off by default.
/// </summary>
public sealed class ExportXlsxComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "export-xlsx",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["export-framework"],
        Provides: ["export:xlsx.table"],
        EnabledByDefault: false,
        Description: "XLSX export provider (xlsx.table): a raw data sheet plus a formula-driven summary sheet, with a hidden round-trip token cell.",
        Tags: ["export", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        var provider = new XlsxExportProvider();
        services.AddSingleton<IExportProvider>(provider);
        services.AddSingleton<IModuleHealth>(new XlsxExportHealth(Manifest, provider));
    }
}

/// <summary>Health of the provider: alive and ready when loaded; the self-test runs its built-in fixture (doc 44 section 9 rule).</summary>
internal sealed class XlsxExportHealth(ComponentManifest manifest, XlsxExportProvider provider) : IModuleHealth
{
    public string ModuleId => manifest.Id;

    public IReadOnlyList<DependencyDeclaration> Dependencies { get; } =
        [.. manifest.DependsOn.Select(d => new DependencyDeclaration(d, DependencyKind.Hard))];

    public ValueTask<HealthResult> LivenessAsync(CancellationToken ct) => ValueTask.FromResult(HealthResult.Pass());

    public ValueTask<HealthResult> ReadinessAsync(CancellationToken ct) => ValueTask.FromResult(HealthResult.Pass());

    public async ValueTask<SelfTestResult> SelfTestAsync(SelfTestScope scope, CancellationToken ct)
    {
        var start = Stopwatch.GetTimestamp();
        var problem = await provider.SelfTestAsync(ct).ConfigureAwait(false);
        var took = Stopwatch.GetElapsedTime(start);
        return problem is null ? new SelfTestResult(HealthStatus.Pass, took) : new SelfTestResult(HealthStatus.Fail, took, true, problem);
    }
}
