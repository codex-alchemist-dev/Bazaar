using Bazaar.Approvals;
using Bazaar.Erasure.Abstractions;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Erasure;

/// <summary>
/// The erasure feature as a Bazaar Component (docs/design/BAZAAR-COMPONENTS.md section 2). Its manifest is declared here so the
/// kernel sees the module. It registers the coordinator, the owner-approved erasure service and the <c>erasure.erase</c> wire
/// handler; the host composes only the providers.
/// </summary>
public sealed class ErasureComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "erasure",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:erasure"],
        Description: "Erases a person's data on owner-approved request, honouring legal holds and recording signed proof of erasure.",
        Tags: ["data", "security"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddModuleHealth(Manifest);
        // The coordinator and the owner-approved route to it (doc 01 C01, doc 15 approvals). The providers are composed by the host:
        // IPersonKeyEraser (AddBazaarErasurePostgres), ILegalHoldReader (AddBazaarLegalHoldReaderPostgres) and the owner-signature
        // verifier (AddBazaarApprovals). IErasureTombstoneWriter comes from the GC module and IErasureParticipant from each subsystem
        // that holds a person's data; with no tombstone writer registered the coordinator appends no tombstone.
        services.AddBazaarErasure();
        // Proof settings (doc 48 section 9): the subject-reference salt and the backup window come from settings, and neither has a
        // default, so with nothing configured no proof is issued. The signer (IErasureProofSigner) and the transactional audit log are
        // composed by the host; with either missing the erasure still runs and the report says the proof was not issued.
        services.TryAddSingleton<ConfiguredErasureProofSettings>(_ => new ConfiguredErasureProofSettings(configuration));
        services.TryAddSingleton<IErasureProofSaltSource>(sp => sp.GetRequiredService<ConfiguredErasureProofSettings>());
        services.TryAddSingleton<IBackupExpirySource>(sp => sp.GetRequiredService<ConfiguredErasureProofSettings>());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IOwnerErasureService, OwnerErasureService>();
        services.AddSingleton<IWireRequestHandler, ErasureEraseHandler>();
    }
}
