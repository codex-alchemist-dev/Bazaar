using Bazaar.Contracts.Wire;

namespace Bazaar.Sdk.Tests;

public sealed class BazaarClientHandshakeTests
{
    [Fact]
    public async Task Handshake_SendsHelloWithOptions_AndExposesWelcomeAndPrincipal()
    {
        await using var server = new FakeServer();
        var options = TestSupport.Options(deviceId: "device-42", clientBuild: "build-7", credential: "secret-token");

        await using var client = await TestSupport.ConnectAsync(server, options);

        Hello hello = TestSupport.Present(server.ReceivedHello);
        Assert.Equal("device-42", hello.DeviceId);
        Assert.Equal("sdk", hello.DeviceClass);
        Assert.Equal("build-7", hello.ClientBuild);
        Assert.Equal("secret-token", hello.Credential);
        Assert.Contains("json", hello.Codecs);
        Assert.Equal(WireProtocol.Major, hello.VersionMin);
        Assert.Equal(WireProtocol.Major, hello.VersionMax);

        Assert.Equal(FakeServer.PrincipalId, client.PrincipalId);
        Assert.Equal("json", client.Welcome.Codec);
        Assert.Equal(30, client.Welcome.HeartbeatIntervalS);
        Assert.Equal(90, client.Welcome.HeartbeatTimeoutS);
        Assert.Null(client.CloseCode);
    }

    [Fact]
    public async Task Welcome_WithUpgradeRequired_ThrowsBazaarUpgradeRequiredException()
    {
        await using var server = new FakeServer { UpgradeRequired = true, MinimumBuild = "0.3.0" };

        var ex = await Assert.ThrowsAsync<BazaarUpgradeRequiredException>(() => TestSupport.ConnectAsync(server));

        Assert.Equal("0.3.0", ex.MinimumBuild);
    }

    [Fact]
    public async Task ServerClosingDuringHandshake_ThrowsBazaarConnectionExceptionWithCloseCode()
    {
        await using var server = new FakeServer { HandshakeCloseCode = WireCloseCodes.AuthFailed };

        var ex = await Assert.ThrowsAsync<BazaarConnectionException>(() => TestSupport.ConnectAsync(server));

        Assert.Equal(WireCloseCodes.AuthFailed, ex.CloseCode);
    }
}
