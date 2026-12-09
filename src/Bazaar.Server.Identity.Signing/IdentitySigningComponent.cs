using Bazaar.Server.ExportFramework;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Identity.Signing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Identity.Signing;

/// <summary>
/// Binds Identity's signing key kind (doc 14, PROPOSED) to the status snapshot signer (doc 77) and the export snapshot signer (doc 76).
/// It registers no key service and no key store: the host that supplies <see cref="ISigningKeyService"/> (with a durable store, the
/// host KEK sealer and an audit sink) turns signing on. With none registered each signer refuses, so nothing signs with a stand-in key.
/// </summary>
public sealed class IdentitySigningComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "identity-signing",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["identity:signing:snapshot-signers", "identity:signing:erasure-proof-signer"],
        SoftDependsOn: ["identity", "security", "identity-kek", "status-incidents", "export-framework"],
        EnabledByDefault: false,
        Description: "Binds Identity's signing keys to the status snapshot signer and the export round-trip token signer.",
        Tags: ["identity", "optional"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        // A host that registered its own key service wins; otherwise the holder builds one from the KEK, store and audit log and
        // exposes it as ISigningKeyService, so other modules (module rebuild, doc 46) sign through the same service. The check is
        // made now, before the forwarder below is added, so the forwarder can never resolve to itself.
        var hostSupplies = services.Any(d => d.ServiceType == typeof(ISigningKeyService));
        services.AddSingleton(sp => new SigningServiceHolder(hostSupplies ? sp.GetService<ISigningKeyService>() : SigningServiceHolder.TryBuild(sp)));
        if (!hostSupplies)
        {
            services.AddSingleton<ISigningKeyService>(sp => sp.GetRequiredService<SigningServiceHolder>().Service!);
        }

        services.AddSingleton<Bazaar.Server.StatusIncidents.Abstractions.ISnapshotSigner>(sp =>
            sp.GetRequiredService<SigningServiceHolder>().Service is { } keys ? new StatusSnapshotSigner(keys) : new RefusingStatusSigner());
        services.AddSingleton<Bazaar.UpdateFeed.IUpdateFeedSigner>(sp =>
            sp.GetRequiredService<SigningServiceHolder>().Service is { } keys ? new UpdateFeedSigner(keys) : new RefusingFeedSigner());
        services.AddSingleton<Bazaar.ModuleRebuild.IRebuildSigningApproval>(sp =>
            sp.GetService<Bazaar.Server.Security.Approvals.IOwnerApprovalEnqueuer>() is { } enqueuer && sp.GetService<Bazaar.Server.Security.Approvals.IApprovalStore>() is { } store
                ? new OwnerRebuildSigningApproval(enqueuer, store, sp.GetService<TimeProvider>() ?? TimeProvider.System)
                : new RefusingRebuildApproval());
        services.AddSingleton<ISnapshotSigner>(sp =>
            sp.GetRequiredService<SigningServiceHolder>().Service is { } keys ? new ExportSnapshotSigner(keys) : NullSnapshotSigner.Instance);
        services.AddSingleton<IBundleManifestSigner>(sp =>
            sp.GetRequiredService<SigningServiceHolder>().Service is { } keys ? new ExportBundleManifestSigner(keys) : NullBundleManifestSigner.Instance);
        // With no key service the erasure runs without a proof and says so; a composed signer that fails closes the erasure instead.
        services.AddSingleton<Bazaar.Erasure.IErasureProofSigner>(sp =>
            sp.GetRequiredService<SigningServiceHolder>().Service is { } keys ? new ErasureProofKeySigner(keys) : new UnavailableErasureProofSigner());
    }

    private sealed class RefusingRebuildApproval : Bazaar.ModuleRebuild.IRebuildSigningApproval
    {
        public Task<Bazaar.ModuleRebuild.RebuildApproval> RequestAsync(Bazaar.ModuleRebuild.RebuildRequest request, CancellationToken ct = default) =>
            Task.FromResult(Bazaar.ModuleRebuild.RebuildApproval.Pending);
    }

    private sealed class RefusingFeedSigner : Bazaar.UpdateFeed.IUpdateFeedSigner
    {
        public Task<Bazaar.UpdateFeed.UpdateFeedSignature> SignAsync(ReadOnlyMemory<byte> digest, CancellationToken ct = default) =>
            throw new Bazaar.UpdateFeed.UpdateFeedSigningException("No signing key service is registered.");
    }

    private sealed class RefusingStatusSigner : Bazaar.Server.StatusIncidents.Abstractions.ISnapshotSigner
    {
        public ValueTask<Bazaar.Server.StatusIncidents.Abstractions.SnapshotSignature> SignAsync(ReadOnlyMemory<byte> canonicalJson, CancellationToken ct) =>
            throw new Bazaar.Server.StatusIncidents.Abstractions.SigningUnavailableException("No signing key service is registered.");

        public ValueTask<ReadOnlyMemory<byte>> PublicKeyDocumentAsync(CancellationToken ct) =>
            throw new Bazaar.Server.StatusIncidents.Abstractions.SigningUnavailableException("No signing key service is registered.");
    }
}
