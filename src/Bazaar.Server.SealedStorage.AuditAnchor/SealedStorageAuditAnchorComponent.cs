using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.SealedStorage.AuditAnchor;

/// <summary>
/// The audit-log anchor module (doc 61 work package 6). It replaces the default local counter-file anchor of sealed storage with
/// <see cref="AuditLogSealAnchor"/>, layered over that same local anchor. Without the audit component the local anchor runs alone and
/// the module's readiness warns.
/// </summary>
public sealed class SealedStorageAuditAnchorComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sealed-storage-audit-anchor",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["sealed-storage"],
        Provides: ["security:sealed-storage-anchor"],
        SoftDependsOn: ["audit"],
        Description: "Keeps the sealed-storage rollback anchor in the audit chain, so a restored or deleted sealed folder is detected even when its local anchor file goes too.",
        Tags: ["security", "storage", "audit", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest, ModuleProbe.Resolves<IAuditLogLookup>("audit-log-lookup"));
        var dataRoot = configuration[KekComponent.DataRootKey]
            ?? throw new InvalidOperationException($"{KekComponent.DataRootKey} is required to place the sealed-storage anchor.");
        var options = new AuditLogSealAnchorOptions
        {
            CoalesceWindow = TimeSpan.TryParse(configuration[AuditLogSealAnchorOptions.CoalesceWindowKey], System.Globalization.CultureInfo.InvariantCulture, out var window)
                ? window
                : new AuditLogSealAnchorOptions().CoalesceWindow,
        };
        options.Validate();
        // The retention-exempt vocabulary (inert until a registry is built from the sources).
        services.AddSingleton<Cdax.Tabula.IAuditOperationSource, SealAnchorAuditOperations>();
        // Replace, not TryAdd: whichever of this module and sealed-storage registers first, the layered anchor is the one resolved.
        services.Replace(ServiceDescriptor.Singleton<ISealAnchor>(sp => new AuditLogSealAnchor(
            new FileSealAnchor(Path.Combine(dataRoot, "sealed-anchor")),
            sp,
            sp.GetService<ILogger<AuditLogSealAnchor>>() ?? NullLogger<AuditLogSealAnchor>.Instance,
            sp.GetService<TimeProvider>(),
            options)));
    }
}
