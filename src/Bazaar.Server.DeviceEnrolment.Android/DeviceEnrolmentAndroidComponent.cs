using System.Security.Cryptography.X509Certificates;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.DeviceEnrolment.Android;

/// <summary>
/// Registers the Android key-attestation verifier for the owner approval key (doc 32 section 5b, PROPOSED). It replaces the refusing default
/// only when <c>Bazaar:DeviceEnrolment:Android:TrustRootsDirectory</c> names a directory holding at least one root (PEM or DER). The module ships no
/// roots, so unconfigured hosts keep refusing every Android enrolment. It keeps whatever attestor was registered before it (the TPM module for Windows and Linux)
/// for the other device classes, so the two modules combine in either configuration.
/// </summary>
public sealed class DeviceEnrolmentAndroidComponent : ICdaxModule
{
    public const string TrustRootsKey = "Bazaar:DeviceEnrolment:Android:TrustRootsDirectory";
    public const string RequireVerifiedBootKey = "Bazaar:DeviceEnrolment:Android:RequireVerifiedBoot";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "device-enrolment-android",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["device-enrolment"],
        Provides: ["feature:device-enrolment-android-attestor"],
        SoftDependsOn: ["device-enrolment-tpm"],
        Description: "Android Keystore key-attestation verifier for the owner approval key; refuses everything until trust roots are configured.",
        Tags: ["identity", "security"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        var roots = LoadRoots(configuration[TrustRootsKey]);
        if (roots.Count == 0)
        {
            return;
        }

        var options = new AndroidAttestationOptions { RequireVerifiedBoot = !bool.TryParse(configuration[RequireVerifiedBootKey], out var requireBoot) || requireBoot };
        var android = new AndroidKeyAttestationVerifier(roots, options);
        var previous = services.LastOrDefault(d => d.ServiceType == typeof(IApprovalKeyAttestor));
        services.RemoveAll<IApprovalKeyAttestor>();
        services.AddSingleton<IApprovalKeyAttestor>(sp => new ClassRoutingAttestor(android, Resolve(previous, sp)));
    }

    private static IApprovalKeyAttestor? Resolve(ServiceDescriptor? descriptor, IServiceProvider services) => descriptor switch
    {
        null => null,
        { ImplementationInstance: IApprovalKeyAttestor instance } => instance,
        { ImplementationFactory: { } factory } => factory(services) as IApprovalKeyAttestor,
        { ImplementationType: { } type } => (IApprovalKeyAttestor)ActivatorUtilities.CreateInstance(services, type),
        _ => null,
    };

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

/// <summary>Sends Android devices to the Android verifier and every other class to the attestor that was registered before it, or refuses when there was none.</summary>
internal sealed class ClassRoutingAttestor(IApprovalKeyAttestor android, IApprovalKeyAttestor? other) : IApprovalKeyAttestor
{
    private static readonly ApprovalKeyAttestationResult _refused = new(Verified: false, HardwareBacked: false, UserAuthPerUse: false);

    public Task<ApprovalKeyAttestationResult> VerifyAsync(DeviceClass deviceClass, byte[] approvalPublicKeySpki, IReadOnlyList<byte[]> attestation, CancellationToken ct = default) =>
        deviceClass == DeviceClass.Android
            ? android.VerifyAsync(deviceClass, approvalPublicKeySpki, attestation, ct)
            : other?.VerifyAsync(deviceClass, approvalPublicKeySpki, attestation, ct) ?? Task.FromResult(_refused);
}
