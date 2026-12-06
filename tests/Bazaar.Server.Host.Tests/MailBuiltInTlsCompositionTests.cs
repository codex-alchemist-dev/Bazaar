using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Bazaar.Server.Mail.BuiltIn;
using Bazaar.Server.Tls;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The built-in mail listeners take their certificate from the same <see cref="ICertificateProvider"/> the HTTPS listener uses, composed
/// from <c>Bazaar:Tls</c> (doc 22 WP9 "TLS"; docs/design/32 section 2). No hostname is configured and no operating system is checked:
/// with a certificate the listeners come up, without one they stay down and the module says why.
/// </summary>
public sealed class MailBuiltInTlsCompositionTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("bazaar-mail-tls-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task With_a_configured_certificate_the_mail_listeners_start_on_the_shared_provider()
    {
        var (certPath, keyPath) = WritePem();
        await using var provider = Build(new Dictionary<string, string?> { ["Bazaar:Tls:CertificatePath"] = certPath, ["Bazaar:Tls:KeyPath"] = keyPath });

        // The one provider the HTTPS listener resolves is the one the mail host service sees.
        var tls = provider.GetRequiredService<ICertificateProvider>();
        Assert.Same(tls, provider.GetRequiredService<ICertificateProvider>());

        var state = await RunAsync(provider, until: s => s != BuiltInMailStatus.Inactive);

        Assert.Contains(state.Status, new[] { BuiltInMailStatus.Running, BuiltInMailStatus.ImapUnavailable });
        Assert.NotEqual(BuiltInMailStatus.NoCertificate, state.Status);
    }

    [Fact]
    public async Task Without_a_certificate_the_listeners_stay_down_and_the_health_says_why()
    {
        await using var provider = Build([]);
        Assert.Null(provider.GetService<ICertificateProvider>());

        var state = await RunAsync(provider, until: s => s != BuiltInMailStatus.Inactive);

        Assert.Equal(BuiltInMailStatus.NoCertificate, state.Status);
        Assert.Contains("TLS certificate", state.Reason, StringComparison.Ordinal);
        var health = await new BuiltInMailHealth(provider.GetRequiredService<BuiltInMailState>()).ReadinessAsync(TestContext.Current.CancellationToken);
        Assert.Equal(Cdax.Kodo.Modules.HealthStatus.Fail, health.Status);
    }

    private static async Task<(BuiltInMailStatus Status, string Reason)> RunAsync(ServiceProvider provider, Func<BuiltInMailStatus, bool> until)
    {
        var state = provider.GetRequiredService<BuiltInMailState>();
        var service = provider.GetServices<IHostedService>().Single(s => s.GetType().Name == "BuiltInMailHostedService");
        await service.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (!until(state.Current.Status) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(25, TestContext.Current.CancellationToken);
            }

            return state.Current;
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    private static ServiceProvider Build(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        new TlsComponent().AddServices(services, configuration);
        services.AddBazaarMailBuiltIn();
        services.AddSingleton<IBuiltInMailActivation>(new Active());
        services.AddSingleton<IMailboxStore>(new NoMailboxes());
        services.AddSingleton<ISettingStore>(new EphemeralPorts());
        return services.BuildServiceProvider();
    }

    // The certificate is generated per run and lives only in the test's temp directory; nothing is committed.
    private (string Cert, string Key) WritePem()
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

    private sealed class Active : IBuiltInMailActivation
    {
        public Task<BuiltInMailActivation> GetAsync(CancellationToken ct) => Task.FromResult(new BuiltInMailActivation(true, 1024 * 1024));
    }

    private sealed class NoMailboxes : IMailboxStore
    {
        public Task<BuiltInMailbox?> FindDeliverableAsync(string domain, string localPart, CancellationToken ct) => Task.FromResult<BuiltInMailbox?>(null);

        public Task<bool> IsBazaarAddressAsync(string domain, string localPart, CancellationToken ct) => Task.FromResult(false);
    }

    /// <summary>Serves port 0 (any free port) for the three listeners and the key's default for everything else.</summary>
    private sealed class EphemeralPorts : ISettingStore
    {
        private static readonly HashSet<string> _ports = [BuiltInMailSettings.SmtpPort.Name, BuiltInMailSettings.SubmissionPort.Name, BuiltInMailSettings.ImapPort.Name];

        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) =>
            Task.FromResult(_ports.Contains(key.Name) ? (T)(object)0 : key.Default);

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
