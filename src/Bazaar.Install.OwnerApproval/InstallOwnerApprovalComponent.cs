using Bazaar.Approvals;
using Bazaar.Degradation;
using Bazaar.Install.Abstractions;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Install.OwnerApproval;

/// <summary>
/// The owner approval provider for the install gate (doc 48 section 1). It registers <see cref="OwnerKeyApprovalVerifier"/> as
/// <see cref="IOwnerApprovalVerifier"/>. The registration is a plain <c>AddSingleton</c>, not <c>TryAdd</c>, on purpose: it must
/// replace the host's deny-all fallback, so a host that loads this module verifies approvals against the owner's keys.
/// It needs an <see cref="IOwnerKeyRegistry"/> registered by another module.
/// </summary>
public sealed class InstallOwnerApprovalComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "install-owner-approval",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["provider:install-owner-approval"],
        // Soft: without the owner key registry no approval verifies, so the install and start gates refuse (docs/design/BAZAAR-COMPONENTS.md section 4.3).
        SoftDependsOn: ["approvals"],
        Description: "Verifies module install approvals against the owner's keys, replacing the host's deny-all fallback.",
        Tags: ["approvals", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSingleton<IOwnerApprovalVerifier>(sp =>
            sp.GetOptional<IOwnerKeyRegistry>("install-owner-approval", "owner-approval") is { } keys
                ? new OwnerKeyApprovalVerifier(keys)
                : new UnverifiedOwnerApproval());
    }

    /// <summary>The stand-in when the owner key registry is not installed. No signature verifies, so every approval is refused.</summary>
    private sealed class UnverifiedOwnerApproval : IOwnerApprovalVerifier
    {
        /// <inheritdoc />
        public bool Verify(ReadOnlySpan<byte> approvalForm, OwnerApprovalSignature signature) => false;
    }
}
