using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Tls;

/// <summary>
/// The TLS module's manifest and registration (docs/design/32 section 2). Reads the <c>Bazaar:Tls</c> section: <c>CertificateSource</c>
/// (the <c>tls.certificate_source</c> value; empty means pem), <c>CertificatePath</c> and <c>KeyPath</c> or <c>PfxPath</c>, and
/// <c>PfxPasswordReference</c>. Paths and a secret reference only, never a key or a password. A bad setting fails the host start.
/// With no TLS setting nothing is registered, so the host can listen on loopback only.
/// </summary>
public sealed class TlsComponent : ICdaxModule
{
    public const string Id = "tls";

    public const string SectionName = "Bazaar:Tls";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: Id,
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["secrets"],
        Provides: ["tls:certificate-provider"],
        Description: "Supplies the server TLS certificate from operator PEM or PFX files; plain ws is allowed only on loopback.",
        Tags: ["tls", "security"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddModuleHealth(Manifest);

        var section = configuration.GetSection(SectionName);
        var source = Read(section, "CertificateSource");
        var certificatePath = Read(section, "CertificatePath");
        var keyPath = Read(section, "KeyPath");
        var pfxPath = Read(section, "PfxPath");
        if (source is null && certificatePath is null && keyPath is null && pfxPath is null)
        {
            return;
        }

        services.AddBazaarTls(new TlsOptions(
            TlsSettings.ParseCertificateSource(source),
            certificatePath,
            keyPath,
            pfxPath,
            Read(section, "PfxPasswordReference")));
    }

    private static string? Read(IConfigurationSection section, string key)
    {
        var value = section[key];
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
