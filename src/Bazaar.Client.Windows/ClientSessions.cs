using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.SignIn;
using Bazaar.Contracts;

namespace Bazaar.Client.Windows;

/// <summary>
/// The one session store of this process, shared by the sign-in screen and the merge identity. It is the DPAPI-sealed file store when Windows
/// allows it (memory only otherwise), so a restart stays signed in. The store is wrapped in a <see cref="SessionCredentialProvider"/>, so the
/// access token of the saved session reaches every pane client as <see cref="ClientCredential"/> and is refreshed before it expires (doc 32 section 5).
/// </summary>
internal static class ClientSessions
{
    private static readonly SessionCredentialProvider _provider = new(FirstRunScreens.SessionStores.Create());

    public static ISessionStore Store => _provider;

    /// <summary>
    /// Loads the saved session, hands the token to <see cref="ClientCredential"/> and attaches the refresh. Call once after the server endpoint is
    /// chosen. A store that cannot be read leaves the head signed out; nothing throws.
    /// </summary>
    public static void StartCredential(Action<string> log)
    {
        try
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(3)); // not motion: the session read budget
            _provider.InitializeAsync(budget.Token).GetAwaiter().GetResult();
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or InvalidOperationException)
        {
            log("Bazaar: the saved session could not be read; sign in again.");
        }

        var service = new HttpSignInService(ClientServer.Current.CreateHttpClient(), _provider, "windows", ProductVersion.Informational);
        _provider.AttachRefresh(service.RefreshAsync);
        ClientCredential.Use(() => _provider.Current);
    }
}
