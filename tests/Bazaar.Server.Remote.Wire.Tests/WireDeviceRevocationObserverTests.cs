using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Components.Remote;
using Bazaar.Server.Wire.Connection;
using Bazaar.Server.Wire.Sync;

namespace Bazaar.Server.Remote.Wire.Tests;

/// <summary>A live socket that records the close it received. Only the members the observer touches are implemented.</summary>
internal sealed class FakeWireConnection(string deviceId) : IWireConnection
{
    public List<(int Code, string Reason)> Closes { get; } = [];

    public Guid ConnectionId { get; } = Guid.CreateVersion7();

    public PrincipalRef Principal => new(Guid.CreateVersion7(), "human");

    public string DeviceId { get; } = deviceId;

    public string DeviceClass => throw new NotImplementedException();

    public IWireCodec Codec => throw new NotImplementedException();

    public IReadOnlyList<StreamCursor> HelloCursors => throw new NotImplementedException();

    public ISubscriptionSession? Subscriptions => null;

    public CancellationToken Closed => CancellationToken.None;

    public bool TryEnqueueEvent(Envelope envelope) => throw new NotImplementedException();

    public bool TryEnqueueLagged(Lagged lagged) => throw new NotImplementedException();

    public ValueTask CloseAsync(int closeCode, string reason)
    {
        Closes.Add((closeCode, reason));
        return ValueTask.CompletedTask;
    }
}

/// <summary>A fixed snapshot of live connections.</summary>
internal sealed class FakeConnectionDirectory(params IWireConnection[] connections) : IWireConnectionDirectory
{
    public IReadOnlyCollection<IWireConnection> Connections { get; } = connections;
}

public sealed class WireDeviceRevocationObserverTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Revoking_a_device_closes_only_its_connections_with_4403()
    {
        var deviceX = Guid.CreateVersion7();
        var deviceY = Guid.CreateVersion7();
        var a = new FakeWireConnection(deviceX.ToString("D"));
        var b = new FakeWireConnection(deviceX.ToString("D"));
        var c = new FakeWireConnection(deviceY.ToString("D"));
        var observer = new WireDeviceRevocationObserver(new FakeConnectionDirectory(a, b, c));

        await observer.DeviceRevokedAsync(deviceX, Ct);

        Assert.Equal([(WireCloseCodes.Revoked, "device revoked")], a.Closes);
        Assert.Equal([(WireCloseCodes.Revoked, "device revoked")], b.Closes);
        Assert.Empty(c.Closes);
        Assert.Equal(4403, WireCloseCodes.Revoked);
    }

    [Fact]
    public async Task Revoking_a_device_with_no_live_connections_closes_nothing()
    {
        var other = new FakeWireConnection(Guid.CreateVersion7().ToString("D"));
        var observer = new WireDeviceRevocationObserver(new FakeConnectionDirectory(other));

        await observer.DeviceRevokedAsync(Guid.CreateVersion7(), Ct);

        Assert.Empty(other.Closes);
    }

    [Fact]
    public async Task Device_id_match_is_exact_and_not_a_prefix_or_other_case()
    {
        var device = Guid.CreateVersion7();
        var upper = new FakeWireConnection(device.ToString("D").ToUpperInvariant());
        var extended = new FakeWireConnection(device.ToString("D") + "-x");
        var observer = new WireDeviceRevocationObserver(new FakeConnectionDirectory(upper, extended));

        await observer.DeviceRevokedAsync(device, Ct);

        Assert.Empty(upper.Closes);
        Assert.Empty(extended.Closes);
    }
}
