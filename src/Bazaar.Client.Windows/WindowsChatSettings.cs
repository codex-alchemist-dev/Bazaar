using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Chat;
using Bazaar.Client.Gc;
using Bazaar.Client.SignIn;
using Bazaar.Contracts;

namespace Bazaar.Client.Windows;

/// <summary>
/// The Windows head's chat settings (doc 30, doc 28). The rules are the shared ones in <see cref="ChatSettingsResolver"/>; this head supplies
/// its own session store (DPAPI), its refresh and the file that remembers the last group chat. With no environment chat, the saved session
/// connects the chat without a prompt, and the group chat is the one remembered last or the server's default.
/// </summary>
internal static class WindowsChatSettings
{
    /// <summary>Device class the server uses to pick a UI profile, and the first part of the device id.</summary>
    public const string DeviceClass = "windows";

    /// <summary>Build label sent in the chat <c>hello</c>.</summary>
    public const string ClientBuild = "bazaar-windows";

    /// <summary>Waits for the server's GC list at start-up, so the window is not held longer than this.</summary>
    public static readonly TimeSpan StartupChoiceBudget = TimeSpan.FromSeconds(3);

    /// <summary>Resolves the chat settings for this launch. Null means no chat; <see cref="ArgumentException"/> means a bad environment or <c>--dev-gc</c> value.</summary>
    /// <exception cref="ArgumentException">The environment or <c>--dev-gc</c> holds an invalid value.</exception>
    public static ChatConnectionSettings? Resolve(
        IReadOnlyList<string> args,
        Func<string, string?> env,
        ISessionStore store,
        Func<ServerEndpoint?> endpoint,
        string lastGcPath,
        TimeProvider time,
        Func<Uri, string, Guid?, Guid?>? chooseServerGc = null) =>
        ChatSettingsResolver.Resolve(args, env, lastGcPath, store, endpoint, time, RefreshAsync, chooseServerGc ?? ChooseServerGc);

    /// <summary>The start-up group chat choice from the server's GC list, within <see cref="StartupChoiceBudget"/>. Null when none can be chosen.</summary>
    public static Guid? ChooseServerGc(Uri server, string token, Guid? remembered) =>
        GcStartChoice.ChooseOnServer(server, token, remembered, DeviceClass, ClientBuild, StartupChoiceBudget);

    /// <summary>Refreshes the saved session against the company server. False when it could not be refreshed.</summary>
    public static async Task<bool> RefreshAsync(ISessionStore store)
    {
        try
        {
            using var http = ClientServer.Current.CreateHttpClient();
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            return (await new HttpSignInService(http, store, DeviceClass, ProductVersion.Informational).RefreshAsync(budget.Token).ConfigureAwait(false)).Succeeded;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>The file that remembers the last group chat, beside the other per-user Bazaar files.</summary>
    public static string LastGcPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bazaar", "last-gc.json");
}
