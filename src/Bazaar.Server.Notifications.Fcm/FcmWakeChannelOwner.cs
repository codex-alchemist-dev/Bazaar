using Cdax.Notifications;

namespace Bazaar.Server.Notifications.Fcm;

/// <summary>
/// Builds the FCM wake channel and owns the HTTP client it sends through. The channel itself is registered as the notification
/// channel and disposed by the host container; this owner disposes only the client.
/// </summary>
/// <remarks>
/// The channel is offered only when it is configured: both <see cref="FcmOptions.ProjectIdSetting"/> and
/// <see cref="FcmOptions.ServiceAccountFileSetting"/> are non-blank. Doc 94 does not name this rule; it follows the two settings
/// that <see cref="FcmOptions"/> already requires. An unconfigured channel is skipped before <see cref="FcmOptions.Validate"/> runs,
/// because validation throws when a setting is missing.
/// </remarks>
public sealed class FcmWakeChannelOwner : IDisposable
{
    private readonly HttpClient _http;

    /// <summary>Builds the channel. A missing or malformed credential fails here, at the first resolve.</summary>
    /// <exception cref="InvalidOperationException">The settings are invalid, or the service-account file is missing or malformed.</exception>
    public FcmWakeChannelOwner(FcmOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _http = FcmWakeChannel.CreateClient();
        try
        {
            Channel = new FcmWakeChannel(new ChannelId(NotificationChannelIds.PushFcm), _http, options);
        }
        catch
        {
            _http.Dispose();
            throw;
        }
    }

    /// <summary>The FCM wake channel.</summary>
    public FcmWakeChannel Channel { get; }

    /// <summary>True when the project id and the service-account file path are both set.</summary>
    public static bool IsConfigured(FcmOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return !string.IsNullOrWhiteSpace(options.ProjectId) && !string.IsNullOrWhiteSpace(options.ServiceAccountFile);
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();
}
