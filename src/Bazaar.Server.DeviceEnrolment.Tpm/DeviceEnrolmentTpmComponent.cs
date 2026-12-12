using System.Security.Cryptography.X509Certificates;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.DeviceEnrolment.Tpm;

/// <summary>
/// Registers the TPM approval-key attestor for Windows and Linux devices (doc 32 section 5b and 5a.2, PROPOSED). It replaces the refusing default only when
/// <c>Bazaar:DeviceEnrolment:Tpm:TrustRootsDirectory</c> (Windows) or <c>LinuxTrustRootsDirectory</c> (Linux) names a directory holding at least one root (PEM or DER). The module ships no
/// roots, so unconfigured hosts keep refusing every enrolment.
/// </summary>
public sealed class DeviceEnrolmentTpmComponent : ICdaxModule
{
    public const string TrustRootsKey = "Bazaar:DeviceEnrolment:Tpm:TrustRootsDirectory";
    public const string LinuxTrustRootsKey = "Bazaar:DeviceEnrolment:Tpm:LinuxTrustRootsDirectory";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "device-enrolment-tpm",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["device-enrolment"],
        Provides: ["feature:device-enrolment-tpm-attestor"],
        Description: "Windows and Linux TPM attestation verifier for the owner approval key; refuses everything until trust roots are configured.",
        Tags: ["identity", "security"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        var roots = LoadRoots(configuration[TrustRootsKey]);
        var linuxRoots = LoadRoots(configuration[LinuxTrustRootsKey]);
        if (roots.Count == 0 && linuxRoots.Count == 0)
        {
            return;
        }

        services.RemoveAll<IApprovalKeyAttestor>();
        services.AddSingleton<IApprovalKeyAttestor>(new TpmApprovalKeyAttestor(roots, linuxTrustRoots: linuxRoots));
    }

    internal static List<X509Certificate2> LoadRoots(string? directory)
    {
        var roots = new List<X509Certificate2>();
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return roots;
        }

        foreach (var file in Directory.EnumerateFiles(directory).Order(StringComparer.Ordinal).Take(64))
        {
            try
            {
                roots.Add(X509CertificateLoader.LoadCertificateFromFile(file));
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                // A file that is not a certificate is skipped; it can only shrink the trust set.
            }
        }

        return roots;
    }
}
