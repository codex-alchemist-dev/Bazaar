namespace Bazaar.Server.Alerts;

/// <summary>
/// The publisher when the module is present but has no store (doc 96 section 9): every publish is a no-op, so a producer's own path
/// keeps working. The rest of the module is inert until a store provider is composed.
/// </summary>
public sealed class NullAlertPublisher : IAlertPublisher
{
    public static NullAlertPublisher Instance { get; } = new();

    public ValueTask<AlertPublishResult?> PublishAsync(AlertPublication publication, CancellationToken ct = default) => ValueTask.FromResult<AlertPublishResult?>(null);

    public ValueTask ResolveAsync(string fingerprint, string producer, CancellationToken ct = default) => ValueTask.CompletedTask;
}
