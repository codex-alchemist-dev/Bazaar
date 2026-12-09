using System.Text.Json;
using Bazaar.Server.Components.Backup.Recovery;
using Cdax.Settings;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.OwnerRecovery.Tests;

/// <summary>The settings bridge of the quorum (doc 48 section 7a, PROPOSED): registry values, shipped defaults, bad values, floors.</summary>
public sealed class QuorumSettingsSourceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeStore : ISettingStore
    {
        public Dictionary<string, object> Values { get; } = [];

        public HashSet<string> Broken { get; } = [];

        public bool Cancel { get; set; }

        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default)
        {
            if (Cancel)
            {
                throw new OperationCanceledException();
            }

            if (Broken.Contains(key.Name))
            {
                throw new InvalidOperationException("stored value fails its validator");
            }

            return Task.FromResult(Values.TryGetValue(key.Name, out var v) ? (T)v : key.Default);
        }

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class Lines : ILogger<SettingsStoreQuorumSettingsSource>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }

    [Fact]
    public async Task Nothing_set_gives_the_shipped_quorum()
    {
        var settings = await new SettingsStoreQuorumSettingsSource(new FakeStore()).GetAsync(Ct);
        var policy = settings.ToPolicy();
        Assert.Equal((3, 2, TimeSpan.FromHours(72)), (policy.BackupOwnerCount, policy.Threshold, policy.RecoveryTimeLock));
        Assert.False(settings.SealBundleWithQuorumKey);
    }

    [Fact]
    public async Task Registry_values_are_read()
    {
        var store = new FakeStore();
        store.Values[OwnerRecoverySettings.BackupOwnerCount.Name] = 5;
        store.Values[OwnerRecoverySettings.Threshold.Name] = 3;
        store.Values[OwnerRecoverySettings.RecoveryTimeLockHours.Name] = 120;
        store.Values[OwnerRecoverySettings.SealBundleWithQuorumKey.Name] = true;
        var settings = await new SettingsStoreQuorumSettingsSource(store).GetAsync(Ct);
        var policy = settings.ToPolicy();
        Assert.Equal((5, 3, TimeSpan.FromHours(120)), (policy.BackupOwnerCount, policy.Threshold, policy.RecoveryTimeLock));
        Assert.True(settings.SealBundleWithQuorumKey);
    }

    [Fact]
    public async Task A_value_that_cannot_be_read_keeps_its_shipped_default_and_logs_only_the_key()
    {
        var store = new FakeStore();
        store.Values[OwnerRecoverySettings.BackupOwnerCount.Name] = 4;
        store.Broken.Add(OwnerRecoverySettings.Threshold.Name);
        var log = new Lines();
        var settings = await new SettingsStoreQuorumSettingsSource(store, log).GetAsync(Ct);
        Assert.Equal(4, settings.BackupOwnerCount);
        Assert.Equal(2, settings.Threshold);
        var line = Assert.Single(log.Messages);
        Assert.Contains(OwnerRecoverySettings.Threshold.Name, line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancellation_is_not_swallowed()
    {
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await new SettingsStoreQuorumSettingsSource(new FakeStore { Cancel = true }).GetAsync(Ct));
    }

    [Fact]
    public async Task The_floors_refuse_k_of_1_with_several_backup_owners_and_a_short_lock()
    {
        var store = new FakeStore();
        store.Values[OwnerRecoverySettings.Threshold.Name] = 1;
        var settings = await new SettingsStoreQuorumSettingsSource(store).GetAsync(Ct);
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.ToPolicy());

        var oneOwner = new FakeStore();
        oneOwner.Values[OwnerRecoverySettings.BackupOwnerCount.Name] = 1;
        oneOwner.Values[OwnerRecoverySettings.Threshold.Name] = 1;
        Assert.Equal(1, (await new SettingsStoreQuorumSettingsSource(oneOwner).GetAsync(Ct)).ToPolicy().Threshold);

        var shortLock = new FakeStore();
        shortLock.Values[OwnerRecoverySettings.RecoveryTimeLockHours.Name] = 1;
        Assert.Throws<ArgumentOutOfRangeException>(() => new SettingsStoreQuorumSettingsSource(shortLock).GetAsync(Ct).AsTask().GetAwaiter().GetResult().ToPolicy());
    }

    [Fact]
    public async Task The_configuration_source_serves_what_was_bound()
    {
        var bound = new QuorumSettings { BackupOwnerCount = 4, Threshold = 3 };
        Assert.Same(bound, await new ConfigurationQuorumSettingsSource(bound).GetAsync(Ct));
    }
}
