using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Identity.Kek.Tests;

public sealed class KekCustodyAuditTests
{
    private static readonly DateTimeOffset _at = new(2026, 11, 29, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Custody_events_reach_the_host_audit_log_without_key_material()
    {
        var log = new CapturingAuditLog();
        var sink = new AuditLogKekCustodyAuditSink(log);

        await sink.RecordAsync(new KekCustodyAuditEvent(_at, "kek.keyring_fallback", "dpapi", "sealed under the keyring"), TestContext.Current.CancellationToken);

        var entry = Assert.Single(log.Entries);
        Assert.Equal("kek.keyring_fallback", entry.Kind);
        Assert.Equal("kek", entry.Actor);
        Assert.Equal(_at, entry.Ts);
        Assert.Contains("\"keyring\":\"dpapi\"", entry.Payload);
        Assert.Contains("sealed under the keyring", entry.Payload);
    }

    [Fact]
    public void A_kek_with_no_custody_sink_is_refused_with_the_module_to_install()
    {
        var configuration = new FakeConfiguration(new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
            ["Bazaar:Host:DataRoot"] = Path.GetTempPath(),
            [KekComponent.KekProviderKey] = "file",
        });
        var services = new ServiceCollection();
        services.AddCdaxModules(configuration, [new KekComponent()]);
        using var provider = services.BuildServiceProvider();

        var ex = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IKekProvider>());
        Assert.Contains("identity-kek-custody-audit", ex.Message);
    }

    [Fact]
    public void The_custody_audit_module_installs_the_spooling_sink_and_its_flusher()
    {
        var configuration = new FakeConfiguration(new Dictionary<string, string?>());
        var services = new ServiceCollection();
        services.AddSingleton<IAuditLog>(new CapturingAuditLog());
        new KekCustodyAuditComponent().AddServices(services, configuration);
        using var provider = services.BuildServiceProvider();

        // The sink needs no audit log, so the KEK can open before the database is up (doc 48 section 5.7); the flusher copies the spool later.
        Assert.IsType<SpoolingKekCustodyAuditSink>(provider.GetRequiredService<IKekCustodyAuditSink>());
        Assert.Contains(provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>(), h => h is KekCustodySpoolFlusher);
    }

    private sealed class CapturingAuditLog : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            Entries.Add(e);
            return Task.CompletedTask;
        }
    }
}
