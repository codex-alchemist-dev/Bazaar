using Bazaar.Server.Host.Composition;
using Bazaar.Server.Notifications;
using Bazaar.Server.Notifications.Fcm;
using Bazaar.Server.Notifications.UnifiedPush;
using Cdax.Core;
using Cdax.Notifications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The notification channel registry in the host (docs/design/94-notifications-channel-registry.md, PROPOSED): the registry resolves
/// through the host, an unconfigured push channel is skipped, and a content-free wake goes through a configured channel.
/// </summary>
public sealed class NotificationsCompositionTests : IDisposable
{
    private const string _dbEnv = "BAZAAR_HOST_NOTIFICATIONS_TEST_DB";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-host-notifications-" + Guid.NewGuid().ToString("N"));

    public NotificationsCompositionTests() => Environment.SetEnvironmentVariable(_dbEnv, "Host=localhost;Database=unused");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(_dbEnv, null);
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private Dictionary<string, string?> Settings(Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataRoot"] = Path.Combine(_root, "data"),
            ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + _dbEnv,
        };
        foreach (var pair in extra ?? [])
        {
            settings[pair.Key] = pair.Value;
        }

        return settings;
    }

    private static IServiceCollection Compose(Dictionary<string, string?> settings, params IChannel[] extraChannels)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddBazaarHostApplication(builder.Configuration);
        // The host registers the Postgres receipt store; these tests have no database, so they swap in the in-memory one.
        builder.Services.Replace(ServiceDescriptor.Singleton<IReceiptStore, InMemoryReceiptStore>());
        foreach (var channel in extraChannels)
        {
            builder.Services.AddSingleton<IChannel>(channel);
        }

        return builder.Services;
    }

    [Fact]
    public void The_default_host_lists_the_registry_and_both_push_providers_after_it()
    {
        var order = ComponentGraph.Order(HostComponents.All.Select(c => c.Manifest)).Select(m => m.Id).ToList();

        Assert.Contains("notifications", order);
        Assert.Contains("notifications-fcm", order);
        Assert.Contains("notifications-unifiedpush", order);
        Assert.True(order.IndexOf("notifications") < order.IndexOf("notifications-fcm"));
        Assert.True(order.IndexOf("notifications") < order.IndexOf("notifications-unifiedpush"));
    }

    [Fact]
    public void The_host_resolves_the_notification_registry()
    {
        using var sp = Compose(Settings()).BuildServiceProvider();

        var registry = sp.GetRequiredService<INotificationChannelRegistry>();

        Assert.IsType<NotificationChannelRegistry>(registry);
    }

    [Fact]
    public void An_unconfigured_fcm_channel_is_skipped_without_error_and_the_unified_push_channel_is_offered()
    {
        using var sp = Compose(Settings()).BuildServiceProvider();

        var ids = sp.GetRequiredService<INotificationChannelRegistry>().List().Select(c => c.Id.Value).ToArray();

        Assert.DoesNotContain(NotificationChannelIds.PushFcm, ids);
        Assert.Contains(NotificationChannelIds.PushUnifiedPush, ids);
    }

    [Fact]
    public async Task A_content_free_wake_goes_through_a_configured_channel()
    {
        var sent = new List<WakeRequest>();
        var channelId = new ChannelId("test-wake");
        using var sp = Compose(Settings(), new RecordingWakeChannel(channelId, sent)).BuildServiceProvider();
        var registry = sp.GetRequiredService<INotificationChannelRegistry>();

        var receipt = await registry.WakeAsync(
            new WakeRequest("wake-1", channelId, "device-endpoint", new WakeKind("notice")),
            TestContext.Current.CancellationToken);

        Assert.Equal("wake-1", receipt.Key);
        var wake = Assert.Single(sent);
        Assert.Equal("notice", wake.Kind.Value);
        // A wake has no text field by design (doc 94, doc 02): only the key, channel, recipient and kind.
        Assert.Equal(
            ["Channel", "Key", "Kind", "Recipient"],
            typeof(WakeRequest).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void A_configured_fcm_channel_with_a_missing_service_account_file_fails_the_start()
    {
        var settings = Settings(new Dictionary<string, string?>
        {
            [FcmOptions.ProjectIdSetting] = "example-project",
            [FcmOptions.ServiceAccountFileSetting] = Path.Combine(_root, "missing-service-account.json"),
        });
        using var sp = Compose(settings).BuildServiceProvider();

        var ex = Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<INotificationChannelRegistry>());

        Assert.Contains(FcmOptions.ServiceAccountFileSetting, ex.Message, StringComparison.Ordinal);
    }

    private sealed class RecordingWakeChannel(ChannelId id, List<WakeRequest> sent) : IWakeChannel
    {
        public ChannelId Id { get; } = id;

        public ChannelKind Kind { get; } = new("wake");

        public Task<DeliveryReceipt> WakeAsync(WakeRequest request, CancellationToken ct)
        {
            sent.Add(request);
            return Task.FromResult(new DeliveryReceipt(request.Key, "recorded-" + sent.Count, AlreadySent: false));
        }
    }
}
