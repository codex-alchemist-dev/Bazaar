using Bazaar.Contracts.Wire;

namespace Bazaar.Sdk.Tests;

/// <summary>Shared timeouts, client options and wire fixtures for the SDK tests.</summary>
internal static class TestSupport
{
    /// <summary>Upper bound on every wait, so a bug fails the test instead of hanging it.</summary>
    public static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);

    /// <summary>Fixed server time used by every fixture.</summary>
    public static readonly DateTimeOffset Timestamp = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Returns the value, failing the test when it is null.</summary>
    public static T Present<T>(T? value) where T : class => value ?? throw new InvalidOperationException("Expected a value.");

    public static BazaarClientOptions Options(
        TimeProvider? time = null,
        TimeSpan? requestTimeout = null,
        string deviceId = "device-test",
        string clientBuild = "sdk-tests",
        string? credential = "credential-test") => new()
        {
            DeviceId = deviceId,
            ClientBuild = clientBuild,
            Credential = credential,
            HandshakeTimeout = Bound,
            RequestTimeout = requestTimeout ?? Bound,
            TimeProvider = time ?? TimeProvider.System,
        };

    public static Task<BazaarClient> ConnectAsync(FakeServer server, BazaarClientOptions? options = null) =>
        BazaarClient.ConnectAsync(server.Transport, options ?? Options(), TestContext.Current.CancellationToken);

    public static WireGcMessage Message(Guid gcId, long n, string text) =>
        new(gcId, n, 1, Guid.NewGuid(), Guid.NewGuid(), text, Timestamp, false, [], null);
}
