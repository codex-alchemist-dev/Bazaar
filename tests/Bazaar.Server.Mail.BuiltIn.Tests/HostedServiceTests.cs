using System.Text.Json;
using Bazaar.Server.Mail.BuiltIn.Tests.Support;
using Bazaar.Server.Tls;
using Cdax.Kodo.Modules;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Mail.BuiltIn.Tests;

internal sealed class FixedActivation(bool active, long maxBytes = 1024 * 1024) : IBuiltInMailActivation
{
    public bool Active { get; set; } = active;

    public Task<BuiltInMailActivation> GetAsync(CancellationToken ct) => Task.FromResult(new BuiltInMailActivation(Active, maxBytes));
}

internal sealed class FixedCertificateProvider(Func<ServerCertificate> load) : ICertificateProvider
{
    public TlsSourceKind Source => TlsSourceKind.Pem;

    public Task<ServerCertificate> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(load());
}

/// <summary>A setting store that serves fixed values by key name and the key's default otherwise. Writes are not needed here.</summary>
internal sealed class FixedSettingStore(Dictionary<string, object> values) : ISettingStore
{
    public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) =>
        Task.FromResult(values.TryGetValue(key.Name, out var value) ? (T)value : key.Default);

    public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

/// <summary>When the listeners run, and what the module reports when they cannot.</summary>
public class HostedServiceTests
{
    private static readonly Dictionary<string, object> _ephemeralPorts = new()
    {
        [BuiltInMailSettings.SmtpPort.Name] = 0,
        [BuiltInMailSettings.SubmissionPort.Name] = 0,
        [BuiltInMailSettings.ImapPort.Name] = 0,
    };

    private static (BuiltInMailHostedService Service, BuiltInMailState State, FixedActivation Activation, ServiceCollection Services) Build(
        bool active = true,
        bool certificate = true,
        bool store = true,
        bool readStore = true,
        bool wideApproved = false,
        Dictionary<string, object>? settings = null)
    {
        var activation = new FixedActivation(active);
        var state = new BuiltInMailState();
        var services = new ServiceCollection();
        services.AddSingleton<IBuiltInMailActivation>(activation);
        services.AddSingleton<ISettingStore>(new FixedSettingStore(settings ?? _ephemeralPorts));
        if (store)
        {
            services.AddSingleton<IMailboxStore>(new InMemoryMailboxStore());
        }

        if (readStore)
        {
            services.AddSingleton<IMailboxReadStore>(new InMemoryReadStore());
        }

        if (certificate)
        {
            services.AddSingleton<ICertificateProvider>(new FixedCertificateProvider(() => new ServerCertificate(TestCertificate.Create(), "hash")));
        }

        var hostOptions = Options.Create(new BuiltInMailHostOptions { OwnerApprovedWideBind = wideApproved });
        var service = new BuiltInMailHostedService(services.BuildServiceProvider(), hostOptions, state, NullLogger<BuiltInMailHostedService>.Instance);
        return (service, state, activation, services);
    }

    private static async Task<HealthResult> ReadinessAsync(BuiltInMailState state) =>
        await new BuiltInMailHealth(state).ReadinessAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task Without_an_activation_or_with_another_back_end_nothing_listens_and_the_module_is_healthy()
    {
        var (service, state, activation, _) = Build(active: false);

        await service.ReconcileAsync(TestContext.Current.CancellationToken);

        Assert.Equal(BuiltInMailStatus.Inactive, state.Current.Status);
        Assert.Equal(HealthStatus.Pass, (await ReadinessAsync(state)).Status);
        Assert.False(activation.Active);

        var noActivation = new BuiltInMailState();
        var bare = new BuiltInMailHostedService(new ServiceCollection().BuildServiceProvider(), Options.Create(new BuiltInMailHostOptions()), noActivation, NullLogger<BuiltInMailHostedService>.Instance);
        await bare.ReconcileAsync(TestContext.Current.CancellationToken);
        Assert.Equal(BuiltInMailStatus.Inactive, noActivation.Current.Status);
    }

    [Fact]
    public async Task A_missing_certificate_provider_leaves_the_listeners_down_and_the_module_unhealthy()
    {
        var (service, state, _, _) = Build(certificate: false);

        await service.ReconcileAsync(TestContext.Current.CancellationToken);

        Assert.Equal(BuiltInMailStatus.NoCertificate, state.Current.Status);
        var health = await ReadinessAsync(state);
        Assert.Equal(HealthStatus.Fail, health.Status);
        Assert.Contains("NoCertificate", health.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_certificate_that_cannot_be_loaded_leaves_the_listeners_down_and_the_module_unhealthy()
    {
        var (service, state, _, services) = Build(certificate: false);
        services.AddSingleton<ICertificateProvider>(new FixedCertificateProvider(() => throw new TlsCertificateException("test", "unreadable")));
        var rebuilt = new BuiltInMailHostedService(
            services.BuildServiceProvider(), Options.Create(new BuiltInMailHostOptions()), state, NullLogger<BuiltInMailHostedService>.Instance);

        await rebuilt.ReconcileAsync(TestContext.Current.CancellationToken);

        Assert.Equal(BuiltInMailStatus.NoCertificate, state.Current.Status);
        Assert.Equal(HealthStatus.Fail, (await ReadinessAsync(state)).Status);
        Assert.NotNull(service);
    }

    [Fact]
    public async Task A_non_loopback_bind_without_the_owner_approval_flag_does_not_start()
    {
        var settings = new Dictionary<string, object>(_ephemeralPorts) { [BuiltInMailSettings.Bind.Name] = "0.0.0.0" };
        var (service, state, _, _) = Build(settings: settings, wideApproved: false);

        await service.ReconcileAsync(TestContext.Current.CancellationToken);

        Assert.Equal(BuiltInMailStatus.WideBindNotApproved, state.Current.Status);
        Assert.Equal(HealthStatus.Fail, (await ReadinessAsync(state)).Status);
    }

    [Fact]
    public async Task A_garbage_bind_value_does_not_start_either()
    {
        var settings = new Dictionary<string, object>(_ephemeralPorts) { [BuiltInMailSettings.Bind.Name] = "everywhere" };
        var (service, state, _, _) = Build(settings: settings, wideApproved: true);

        await service.ReconcileAsync(TestContext.Current.CancellationToken);

        Assert.Equal(BuiltInMailStatus.WideBindNotApproved, state.Current.Status);
    }

    [Fact]
    public async Task With_loopback_a_certificate_and_a_store_both_listeners_start_and_stop_with_the_choice()
    {
        var (service, state, activation, _) = Build();

        await service.ReconcileAsync(TestContext.Current.CancellationToken);
        Assert.Equal(BuiltInMailStatus.Running, state.Current.Status);
        Assert.Equal(HealthStatus.Pass, (await ReadinessAsync(state)).Status);

        activation.Active = false;
        await service.ReconcileAsync(TestContext.Current.CancellationToken);
        Assert.Equal(BuiltInMailStatus.Inactive, state.Current.Status);

        activation.Active = true;
        await service.ReconcileAsync(TestContext.Current.CancellationToken);
        Assert.Equal(BuiltInMailStatus.Running, state.Current.Status);

        activation.Active = false;
        await service.ReconcileAsync(TestContext.Current.CancellationToken);
        Assert.Equal(BuiltInMailStatus.Inactive, state.Current.Status);
    }

    [Fact]
    public async Task A_wide_bind_with_the_owner_approval_flag_starts()
    {
        var settings = new Dictionary<string, object>(_ephemeralPorts) { [BuiltInMailSettings.Bind.Name] = "0.0.0.0" };
        var (service, state, activation, _) = Build(settings: settings, wideApproved: true);

        await service.ReconcileAsync(TestContext.Current.CancellationToken);
        Assert.Equal(BuiltInMailStatus.Running, state.Current.Status);

        activation.Active = false;
        await service.ReconcileAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Without_a_mailbox_store_the_module_is_unhealthy_not_open()
    {
        var (service, state, _, _) = Build(store: false);

        await service.ReconcileAsync(TestContext.Current.CancellationToken);

        Assert.Equal(BuiltInMailStatus.Failed, state.Current.Status);
        Assert.Equal(HealthStatus.Fail, (await ReadinessAsync(state)).Status);
    }

    [Fact]
    public async Task Without_a_read_store_the_imap_listener_stays_down_and_the_module_is_unhealthy_while_smtp_runs()
    {
        var (service, state, _, _) = Build(readStore: false);

        await service.ReconcileAsync(TestContext.Current.CancellationToken);

        Assert.Equal(BuiltInMailStatus.ImapUnavailable, state.Current.Status);
        Assert.Equal(HealthStatus.Fail, (await ReadinessAsync(state)).Status);
    }

    [Fact]
    public async Task An_imap_port_that_is_already_taken_leaves_smtp_up_and_reports_the_module_unhealthy()
    {
        using var taken = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        taken.Start();
        var settings = new Dictionary<string, object>(_ephemeralPorts) { [BuiltInMailSettings.ImapPort.Name] = ((System.Net.IPEndPoint)taken.LocalEndpoint).Port };
        var (service, state, _, _) = Build(settings: settings);

        await service.ReconcileAsync(TestContext.Current.CancellationToken);

        Assert.Equal(BuiltInMailStatus.ImapUnavailable, state.Current.Status);
        Assert.Equal(HealthStatus.Fail, (await ReadinessAsync(state)).Status);
    }

    [Fact]
    public async Task A_port_that_is_already_taken_fails_cleanly()
    {
        using var taken = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        taken.Start();
        var port = ((System.Net.IPEndPoint)taken.LocalEndpoint).Port;
        var settings = new Dictionary<string, object>
        {
            [BuiltInMailSettings.SmtpPort.Name] = port,
            [BuiltInMailSettings.SubmissionPort.Name] = 0,
        };
        var (service, state, _, _) = Build(settings: settings);

        await service.ReconcileAsync(TestContext.Current.CancellationToken);

        Assert.Equal(BuiltInMailStatus.Failed, state.Current.Status);
        Assert.DoesNotContain(port.ToString(System.Globalization.CultureInfo.InvariantCulture), state.Current.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_extension_registers_fail_closed_defaults_the_health_contract_and_the_hosted_service()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBazaarMailBuiltIn();
        new MailBuiltInComponent().AddServices(services, new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        Assert.IsType<DenyAllMailboxAuthenticator>(provider.GetRequiredService<IMailboxAuthenticator>());
        Assert.IsType<DeferringMailSink>(provider.GetRequiredService<IInboundMailSink>());
        Assert.IsType<DeferringMailSink>(provider.GetRequiredService<IMailSubmissionSink>());
        Assert.Contains(provider.GetServices<IModuleHealth>(), h => h.ModuleId == "mail-builtin");
        Assert.Contains(provider.GetServices<IHostedService>(), h => h is BuiltInMailHostedService);
        Assert.False(provider.GetRequiredService<IOptions<BuiltInMailHostOptions>>().Value.OwnerApprovedWideBind);
    }

    [Fact]
    public async Task The_owner_approval_flag_is_read_from_configuration_and_is_off_without_it()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Mail:BuiltIn:OwnerApprovedWideBind"] = "true" })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddBazaarMailBuiltIn();
        await using var provider = services.BuildServiceProvider();

        Assert.True(provider.GetRequiredService<IOptions<BuiltInMailHostOptions>>().Value.OwnerApprovedWideBind);
    }

    [Fact]
    public void The_component_manifest_is_a_provider_for_the_builtin_mail_back_end()
    {
        var manifest = new MailBuiltInComponent().Manifest;

        Assert.Equal("mail-builtin", manifest.Id);
        Assert.Equal(Cdax.Core.ComponentKind.Provider, manifest.Kind);
        Assert.Contains("mail:provider:builtin", manifest.Provides);
    }
}
