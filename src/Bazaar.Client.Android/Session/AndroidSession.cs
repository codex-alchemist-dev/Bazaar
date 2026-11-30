using Android.Content;
using Avalonia.Controls;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.SignIn;
using Bazaar.Client.SignIn.Avalonia;
using Bazaar.Client.SignIn.Storage;
using Bazaar.Contracts;

namespace Bazaar.Client.Android.Session;

/// <summary>
/// Sign-in on the phone (doc 29 Components, doc 32 sections 4 and 5, doc 45 section 2.6). It builds the shared sign-in screen over
/// the Keystore-sealed session file and, once this device holds a session, gives <see cref="ClientServer.Current"/> the access
/// token as its credential so every HTTP and wire client built afterwards sends it. The shared credential and start-screen work
/// owns the refresh loop; this head only supplies the Android parts and applies the saved session at start and after sign-in.
/// UNVERIFIED on device: this head cannot be built in CI.
/// </summary>
public sealed class AndroidSession
{
    private readonly ISessionStore _store;

    private AndroidSession(ISessionStore store, SignInViewModel model)
    {
        _store = store;
        Model = model;
        model.SignedIn += async (_, _) => await ApplyAsync().ConfigureAwait(false);
    }

    /// <summary>The sign-in screen's model.</summary>
    public SignInViewModel Model { get; }

    /// <summary>The saved-session store, shared with enrolment and the approvals source.</summary>
    public ISessionStore Store => _store;

    /// <summary>Builds the Android session parts for <paramref name="endpoint"/>.</summary>
    public static AndroidSession Create(Context context, ServerEndpoint endpoint)
    {
        var path = Path.Combine(context.FilesDir?.AbsolutePath ?? Path.GetTempPath(), "session.bin");
        var store = new ProtectedFileSessionStore(path, new AndroidSecretProtector());
        var service = new HttpSignInService(endpoint.CreateHttpClient(), store, "android", ProductVersion.Informational);
        return new AndroidSession(store, new SignInViewModel(service, new AndroidUrlLauncher(() => context)));
    }

    /// <summary>The sign-in screen. Start it with <see cref="SignInViewModel.StartAsync"/>.</summary>
    public Control CreateView() => SignInView.Create(Model);

    /// <summary>Forwards a <c>bazaar://signin</c> address the system delivered to the activity.</summary>
    public Task AcceptLaunchAddressAsync(string address) => Model.AcceptLaunchAddressAsync(address);

    /// <summary>Puts the saved access token on <see cref="ClientServer.Current"/>. Does nothing when signed out.</summary>
    public async Task ApplyAsync(CancellationToken cancellationToken = default)
    {
        if (await _store.LoadAsync(cancellationToken).ConfigureAwait(false) is { } session)
        {
            ClientServer.Use(ClientServer.Current with { Credential = session.AccessToken });
        }
    }
}
