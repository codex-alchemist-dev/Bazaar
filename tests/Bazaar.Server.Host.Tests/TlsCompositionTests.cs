using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Tls;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>The host composes Bazaar.Server.Tls and refuses plain listeners off loopback (docs/design/32 section 2).</summary>
public sealed class TlsCompositionTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("bazaar-tls-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Component_is_part_of_the_host_component_list()
    {
        Assert.Contains(HostComponents.All, c => c.Manifest.Id == TlsComponent.Id);
    }

    [Fact]
    public async Task Host_resolves_a_pem_certificate_provider_from_configuration()
    {
        var (certPath, keyPath) = WriteTestPem();
        var provider = Build(new Dictionary<string, string?>
        {
            ["Bazaar:Tls:CertificatePath"] = certPath,
            ["Bazaar:Tls:KeyPath"] = keyPath,
        }).GetRequiredService<ICertificateProvider>();

        Assert.Equal(TlsSourceKind.Pem, provider.Source);
        using var loaded = await provider.LoadAsync(TestContext.Current.CancellationToken);
        Assert.True(loaded.Certificate.HasPrivateKey);
        Assert.Equal(64, loaded.PublicKeyHash.Length);
    }

    [Fact]
    public void No_tls_setting_registers_no_provider()
    {
        Assert.Null(Build([]).GetService<ICertificateProvider>());
    }

    [Fact]
    public void Half_a_pem_pair_fails_the_host_start()
    {
        Assert.Throws<ArgumentException>(() => Build(new Dictionary<string, string?> { ["Bazaar:Tls:CertificatePath"] = "x.pem" }));
    }

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("192.168.1.20")]
    [InlineData("::")]
    public void Non_loopback_plain_listener_is_refused(string address)
    {
        var ex = Assert.Throws<TlsRequiredException>(() => HostTlsListener.Resolve(IPAddress.Parse(address), provider: null));
        Assert.Contains("docs/design/32 section 2", ex.Message);
    }

    [Fact]
    public void Kestrel_listen_off_loopback_without_tls_configuration_is_refused()
    {
        using var services = Build([]);
        var kestrel = new KestrelServerOptions { ApplicationServices = services };

        Assert.Throws<TlsRequiredException>(() => HostTlsListener.Listen(kestrel, IPAddress.Any, 7390));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    public void Loopback_may_listen_without_tls(string address)
    {
        Assert.Null(HostTlsListener.Resolve(IPAddress.Parse(address), provider: null));
    }

    [Fact]
    public void Non_loopback_listener_loads_the_configured_certificate()
    {
        var (certPath, keyPath) = WriteTestPem();
        using var services = Build(new Dictionary<string, string?>
        {
            ["Bazaar:Tls:CertificatePath"] = certPath,
            ["Bazaar:Tls:KeyPath"] = keyPath,
        });

        using var certificate = HostTlsListener.Resolve(IPAddress.Any, services.GetRequiredService<ICertificateProvider>());

        Assert.NotNull(certificate);
    }

    private static ServiceProvider Build(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        new Bazaar.Server.Tls.TlsComponent().AddServices(services, configuration);
        return services.BuildServiceProvider();
    }

    // The certificate is generated per run and lives only in the test's temp directory; nothing is committed.
    private (string Cert, string Key) WriteTestPem()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=bazaar-test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var certPath = Path.Combine(_directory, "server.pem");
        var keyPath = Path.Combine(_directory, "server.key");
        File.WriteAllText(certPath, certificate.ExportCertificatePem());
        File.WriteAllText(keyPath, key.ExportPkcs8PrivateKeyPem());
        return (certPath, keyPath);
    }
}
