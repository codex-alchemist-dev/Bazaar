namespace Bazaar.Client.Push.Fcm;

/// <summary>
/// The FCM push provider (<c>android.push_provider</c> = <c>fcm</c>). It registers the device's FCM token as the wake-up address and
/// carries no message content (doc 29, Background delivery).
/// </summary>
public sealed class FcmPushProvider : IPushProvider
{
    private readonly IFcmTokenSource _tokens;

    public FcmPushProvider(IFcmTokenSource tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        _tokens = tokens;
    }

    /// <inheritdoc />
    public string Name => "fcm";

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">FCM returned no registration token.</exception>
    public async Task<string> RegisterAsync(CancellationToken ct)
    {
        var token = await _tokens.GetRegistrationTokenAsync(ct).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(token)
            ? throw new InvalidOperationException("FCM returned no registration token.")
            : token;
    }
}
