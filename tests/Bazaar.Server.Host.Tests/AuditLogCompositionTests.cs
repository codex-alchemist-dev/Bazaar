using Bazaar.Roles;
using Bazaar.Roles.Abstractions;
using Bazaar.Server.AuditSinks;
using Bazaar.Server.AuditSinks.Postgres;
using Bazaar.Server.AuditView;
using Bazaar.Server.AuditView.Postgres;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.ProgramLogs;
using Bazaar.Server.ProgramLogs.Abstractions;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Audit.Components;
using Bazaar.Server.Security.Audit.Db;
using Cdax.Annales;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The audit log, its sinks and view, and the program log (doc 81 sections 5 and 6, doc 40, doc 48 section 5.4) composed through the host.
/// No database is opened: the Postgres data source is built from a connection string but never connects.
/// </summary>
public sealed class AuditLogCompositionTests : IDisposable
{
    private readonly string _dataRoot = Path.Combine(Path.GetTempPath(), "bazaar-audit-composition-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dataRoot))
        {
            Directory.Delete(_dataRoot, recursive: true);
        }
    }

    private static readonly DateTimeOffset _at = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private ServiceProvider Build(Action<IServiceCollection>? beforeModules = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Host:DataRoot"] = _dataRoot })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost;Database=unused"));
        beforeModules?.Invoke(services);
        services.AddCdaxModules(configuration,
        [
            new AuditComponent(),
            new RolesComponent(),
            new ProgramLogsComponent(),
            new AuditSinksComponent(),
            new AuditSinksPostgresComponent(),
            new AuditViewComponent(),
            new AuditViewPostgresComponent(),
        ]);
        // The provider components are manifest-only, so the host calls their Add* extensions by name (as HostApplicationExtensions does).
        services.AddBazaarAuditSinksPostgres();
        services.AddBazaarAuditViewPostgres();
        return services.BuildServiceProvider(validateScopes: true);
    }

    [Fact]
    public void The_host_lists_each_audit_and_program_log_component_once_and_orders_them()
    {
        var manifests = HostComponents.All.Select(c => c.Manifest).ToList();
        foreach (var id in new[] { "audit", "audit-reader", "program-logs", "audit-sinks", "auditsinks", "audit-view", "audit-view-postgres" })
        {
            Assert.Single(manifests, m => m.Id == id);
        }

        var order = Cdax.Core.ComponentGraph.Order(manifests).Select(m => m.Id).ToList();
        Assert.True(order.IndexOf("audit") < order.IndexOf("audit-view"));
        Assert.True(order.IndexOf("audit-view") < order.IndexOf("audit-view-postgres"));
        Assert.True(order.IndexOf("audit-sinks") < order.IndexOf("auditsinks"));
        Assert.Equal("auditsinks", manifests.Single(m => m.Id == "auditsinks").MigrationNamespace);
    }

    [Fact]
    public void The_audit_sink_the_program_log_sink_and_the_audit_view_resolve_through_the_host()
    {
        using var sp = Build(services => services.AddSingleton<IPermissionChecker>(new DenyEverything()));

        Assert.IsType<PostgresAuditLog>(sp.GetRequiredService<IAuditLog>());
        Assert.IsType<DayFileProgramLogSink>(sp.GetRequiredService<IProgramLogFileSink>());
        Assert.NotNull(sp.GetRequiredService<IAuditViewService>());
        Assert.IsType<PostgresAuditViewSource>(sp.GetRequiredService<IAuditViewSource>());
        Assert.IsType<PostgresAuditSinkSource>(sp.GetRequiredService<IAuditSinkSource>());
    }

    [Fact]
    public async Task A_program_log_entry_and_an_audit_record_each_land_only_in_their_own_store()
    {
        var audit = new RecordingAuditLog();
        using var sp = Build(services =>
        {
            services.AddSingleton<IAuditLog>(audit);
            services.AddSingleton<IPermissionChecker>(new DenyEverything());
        });
        var ct = TestContext.Current.CancellationToken;

        var pipeline = sp.GetRequiredService<ProgramLogPipeline>();
        await pipeline.WriteAsync(
            new ProgramLogEntry(_at, ProgramLogLevel.Information, "composition-probe", "probe.template", "program log probe line"),
            ct);
        await sp.GetRequiredService<IAuditLog>().AppendAsync(
            new AuditEntry(_at, "system:composition-probe", "composition.probe", "{\"probe\":\"audit record\"}"),
            ct);

        var single = Assert.Single(audit.Entries);
        Assert.Equal("composition.probe", single.Kind);
        Assert.DoesNotContain("program log probe line", single.Payload, StringComparison.Ordinal);

        var logText = string.Concat(Directory.EnumerateFiles(Path.Combine(_dataRoot, "logs"), "*.jsonl", SearchOption.AllDirectories)
            .Select(f => File.ReadAllText(f)));
        Assert.Contains("program log probe line", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("composition.probe", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("audit record", logText, StringComparison.Ordinal);
    }

    private sealed class RecordingAuditLog : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            Entries.Add(e);
            return Task.CompletedTask;
        }
    }

    private sealed class DenyEverything : IPermissionChecker
    {
        public Task<bool> IsAllowedAsync(Guid principalId, PrincipalKind kind, Capability capability, Scope scope, CancellationToken ct = default) =>
            Task.FromResult(false);
    }
}
