namespace Bazaar.Client.Push;

/// <summary>
/// Sends this device's push address to the server (<c>device.registerPush</c>). The wire payload and the server handler are not
/// specified yet (doc 94 is PROPOSED; the notifications server modules are wired by another thread), so the head supplies the
/// sender and this module fixes only the rule: the address is sent only after sign-in and again whenever it changes.
/// </summary>
public interface IPushRegistrationSink
{
    /// <summary>Stores <paramref name="token"/> for <paramref name="provider"/> on the server for this signed-in device.</summary>
    Task SendAsync(string provider, string token, CancellationToken ct);
}

/// <summary>Registers the selected provider's address with the server, once and again on a token change.</summary>
public sealed class PushRegistrar(IPushProvider provider, IPushRegistrationSink sink, Func<bool> signedIn)
{
    private string? _last;

    /// <summary>
    /// Registers when the device is signed in and the address differs from the last one sent. Returns false when nothing was sent
    /// (signed out, unchanged, or the provider has no address); a failed send leaves the address unsent so the next call retries.
    /// </summary>
    public async Task<bool> RegisterAsync(CancellationToken ct)
    {
        if (!signedIn())
        {
            return false;
        }

        string token;
        try
        {
            token = await provider.RegisterAsync(ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        if (string.Equals(token, _last, StringComparison.Ordinal))
        {
            return false;
        }

        await sink.SendAsync(provider.Name, token, ct).ConfigureAwait(false);
        _last = token;
        return true;
    }
}
