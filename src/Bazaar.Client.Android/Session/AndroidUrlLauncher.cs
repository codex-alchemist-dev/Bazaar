using Android.Content;
using Bazaar.Client.SignIn;

namespace Bazaar.Client.Android.Session;

/// <summary>
/// Opens the server's sign-in page in the person's browser (doc 32 section 4, doc 45 section 2.6). The page runs the passkey
/// ceremony, the one WebAuthn flow the server has, and hands back a single-use code that returns here as
/// <c>bazaar://signin</c> (see <see cref="MainActivity"/>). The app never draws a passkey or password prompt.
/// </summary>
public sealed class AndroidUrlLauncher(Func<Context?> context) : IUrlLauncher
{
    /// <inheritdoc />
    public Task<bool> OpenAsync(Uri address, CancellationToken cancellationToken = default)
    {
        var current = context();
        if (current is null || address.Scheme is not ("https" or "http"))
        {
            return Task.FromResult(false);
        }

        try
        {
            var intent = new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(address.AbsoluteUri))
                .AddFlags(ActivityFlags.NewTask);
            current.StartActivity(intent);
            return Task.FromResult(true);
        }
        catch (global::Android.Content.ActivityNotFoundException)
        {
            return Task.FromResult(false);
        }
    }
}
