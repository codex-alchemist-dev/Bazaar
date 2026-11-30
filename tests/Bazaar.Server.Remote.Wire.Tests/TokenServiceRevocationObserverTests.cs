using System.Text.Json.Nodes;
using Bazaar.Server.Components.Remote;
using Bazaar.Server.PrivacyAudit;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Wire.Connection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Remote.Wire.Tests;

/// <summary>In-memory audit sink for the revocation tests.</summary>
internal sealed class RecordingAuditLog : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Entries.Add(e);
        return Task.CompletedTask;
    }
}

/// <summary>Records every device revocation it is told about.</summary>
internal sealed class RecordingRevocationObserver : IDeviceRevocationObserver
{
    public List<Guid> Revoked { get; } = [];

    public ValueTask DeviceRevokedAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        Revoked.Add(deviceId);
        return ValueTask.CompletedTask;
    }
}

/// <summary>Fails every notification with a message that must not reach the caller of RevokeDeviceAsync.</summary>
internal sealed class ThrowingRevocationObserver : IDeviceRevocationObserver
{
    public int Calls { get; private set; }

    public ValueTask DeviceRevokedAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        Calls++;
        throw new InvalidOperationException("observer failed");
    }
}

/// <summary>Issues a fixed token string; the observer tests do not inspect it.</summary>
internal sealed class StubAccessTokenIssuer : IAccessTokenIssuer
{
    public string Issue(Guid deviceId, Guid humanId, DateTimeOffset expiresAt) => "access-stub";
}

public sealed class TokenServiceRevocationObserverTests
{
    private static readonly DateTimeOffset _start = new(2026, 11, 2, 9, 0, 0, TimeSpan.Zero);
    private static readonly PrincipalRef _owner = new(Guid.Parse("0197a000-0000-7000-8000-00000000a001"), "human");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Harness(TokenService Service, InMemoryRefreshCredentialStore Store, RecordingAuditLog Log, Guid DeviceId, string Secret);

    /// <summary>A device with one live credential, wired to the given observers.</summary>
    private static async Task<Harness> CreateAsync(params IDeviceRevocationObserver[] observers)
    {
        var time = new FakeTimeProvider(_start);
        var store = new InMemoryRefreshCredentialStore();
        var log = new RecordingAuditLog();
        var service = new TokenService(
            store,
            new StubAccessTokenIssuer(),
            new PrivacyAuditRecorder(log, time),
            Options.Create(new RemoteTokenOptions()),
            time,
            observers);

        var deviceId = Guid.CreateVersion7(_start);
        var humanId = Guid.CreateVersion7(_start);
        var secret = RefreshCredentialSecret.Generate();
        await store.CreateDeviceAsync(
            new DeviceRecord(deviceId, humanId, "test device", "linux", Revision: 1, RevokedAt: null),
            Guid.CreateVersion7(_start),
            RefreshCredentialSecret.Hash(secret),
            _start,
            _start.AddDays(30),
            Ct);

        return new Harness(service, store, log, deviceId, secret);
    }

    private static DeviceInfo DeviceOf(Guid deviceId) => new(deviceId.ToString("D"), "linux", "test-build");

    [Fact]
    public async Task RevokeDeviceAsync_notifies_the_observer_once_with_the_device_id()
    {
        var observer = new RecordingRevocationObserver();
        var h = await CreateAsync(observer);

        await h.Service.RevokeDeviceAsync(h.DeviceId, _owner, Ct);

        Assert.Equal([h.DeviceId], observer.Revoked);
    }

    [Fact]
    public async Task Revoking_an_already_revoked_device_does_not_notify_again()
    {
        var observer = new RecordingRevocationObserver();
        var h = await CreateAsync(observer);
        await h.Service.RevokeDeviceAsync(h.DeviceId, _owner, Ct);

        await h.Service.RevokeDeviceAsync(h.DeviceId, _owner, Ct);

        Assert.Single(observer.Revoked);
    }

    [Fact]
    public async Task Refresh_token_reuse_notifies_the_observer()
    {
        var observer = new RecordingRevocationObserver();
        var h = await CreateAsync(observer);
        await h.Service.RefreshAsync(h.Secret, DeviceOf(h.DeviceId), Ct);

        await Assert.ThrowsAsync<TokenRefreshException>(() => h.Service.RefreshAsync(h.Secret, DeviceOf(h.DeviceId), Ct));

        Assert.Equal([h.DeviceId], observer.Revoked);
    }

    [Fact]
    public async Task Ordinary_rotation_does_not_notify_the_observer()
    {
        var observer = new RecordingRevocationObserver();
        var h = await CreateAsync(observer);

        await h.Service.RefreshAsync(h.Secret, DeviceOf(h.DeviceId), Ct);

        Assert.Empty(observer.Revoked);
    }

    [Fact]
    public async Task Throwing_observer_does_not_make_RevokeDeviceAsync_throw_and_the_revocation_stands()
    {
        var failing = new ThrowingRevocationObserver();
        var after = new RecordingRevocationObserver();
        var h = await CreateAsync(failing, after);

        await h.Service.RevokeDeviceAsync(h.DeviceId, _owner, Ct);

        Assert.Equal(1, failing.Calls);
        Assert.Equal([h.DeviceId], after.Revoked); // a later observer is still told
        var device = await h.Store.FindDeviceAsync(h.DeviceId, Ct);
        Assert.NotNull(device?.RevokedAt);
        Assert.Single(h.Log.Entries);
    }

    [Fact]
    public async Task Throwing_observer_does_not_make_refresh_reuse_throw_anything_but_the_reuse_failure()
    {
        var h = await CreateAsync(new ThrowingRevocationObserver());
        await h.Service.RefreshAsync(h.Secret, DeviceOf(h.DeviceId), Ct);

        var ex = await Assert.ThrowsAsync<TokenRefreshException>(() => h.Service.RefreshAsync(h.Secret, DeviceOf(h.DeviceId), Ct));

        Assert.Equal(TokenRefreshFailure.ReuseDetected, ex.Failure);
        Assert.NotNull((await h.Store.FindDeviceAsync(h.DeviceId, Ct))!.RevokedAt);
    }

    [Fact]
    public async Task Without_observers_revocation_still_works()
    {
        var h = await CreateAsync();

        await h.Service.RevokeDeviceAsync(h.DeviceId, _owner, Ct);

        Assert.NotNull((await h.Store.FindDeviceAsync(h.DeviceId, Ct))!.RevokedAt);
    }
}
