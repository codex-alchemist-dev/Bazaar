using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Bazaar.Server.Identity.Kek.Tests;

public sealed class KekComponentStartTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-kekstart-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task Starting_the_host_services_on_a_fresh_install_creates_the_key_file_owner_only()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Host:DataVolume:DevOptOut"] = "true", [KekComponent.DataRootKey] = _root })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost"));
        services.AddSingleton<IKekCustodyAuditSink, NullCustodyAudit>();
        // On Windows the default kind is dpapi, which resolves only when its provider module is registered (as the composed host does).
        if (OperatingSystem.IsWindows())
            services.AddSingleton<IKekProviderRegistration, DpapiKekRegistration>();
        new KekComponent().AddServices(services, configuration);
        using var provider = services.BuildServiceProvider();

        foreach (var hosted in provider.GetServices<IHostedService>())
            await hosted.StartAsync(CancellationToken.None);

        var keyPath = KekProviderFactory.KeyPathFor(KekProviderFactory.DefaultKind, _root);
        Assert.Contains(provider.GetServices<IHostedService>(), h => h is KekStartupOpener);
        Assert.True(File.Exists(keyPath));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(keyPath));
    }

    [Fact]
    public void Without_a_boot_root_and_without_the_dev_opt_out_a_start_never_creates_a_key()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [KekComponent.DataRootKey] = _root })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost"));
        services.AddSingleton<IKekCustodyAuditSink, NullCustodyAudit>();
        new KekComponent().AddServices(services, configuration);
        using var provider = services.BuildServiceProvider();

        Assert.Throws<KekMissingException>(() => provider.GetRequiredService<IKekProvider>());
        Assert.False(Directory.Exists(_root));
    }

    private sealed class NullCustodyAudit : IKekCustodyAuditSink
    {
        public ValueTask RecordAsync(KekCustodyAuditEvent auditEvent, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }
}
