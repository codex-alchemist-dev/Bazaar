using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Chat;
using Bazaar.Client.Gc;
using Bazaar.Client.SignIn;

namespace Bazaar.Client.Linux;

/// <summary>
/// Decides what the Linux head's chat connects to (doc 30). The rules are the shared ones in <see cref="ChatSettingsResolver"/>: the environment
/// (<c>BAZAAR_SERVER</c>, <c>BAZAAR_GC</c>, <c>BAZAAR_TOKEN</c>) and <c>--dev-gc</c> first; otherwise the server this build was made for, the saved
/// session's token, and the group chat the server picks (the remembered one while the person is a member, else the default GC of the GC list).
/// No saved session, no group chat to open, or an endpoint that refuses contact means null: the window opens on the Dashboard (or the
/// sign-in screen). A remembered group chat is only used on the server it was remembered for, so a saved token is never sent to another server.
/// </summary>
internal static class LinuxChatSettings
{
    public const string DevGcFlag = ChatSettingsResolver.DevGcFlag;

    /// <summary>Build label sent in the chat <c>hello</c>.</summary>
    public const string ClientBuild = "bazaar-linux";

    /// <summary>Waits for the server's GC list at start-up, so the window is not held longer than this.</summary>
    public static readonly TimeSpan StartupChoiceBudget = TimeSpan.FromSeconds(3);

    /// <exception cref="ArgumentException">The environment or <c>--dev-gc</c> holds an invalid value.</exception>
    public static ChatConnectionSettings? Resolve(
        IReadOnlyList<string> args,
        Func<string, string?> env,
        LinuxPaths paths,
        ISessionStore store,
        Func<ServerEndpoint?> endpoint,
        TimeProvider time,
        Func<ISessionStore, Task<bool>> refresh,
        Func<Uri, string, Guid?, Guid?>? chooseServerGc = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(store);

        return ChatSettingsResolver.Resolve(args, env, paths.LastGcFile, store, endpoint, time, refresh, chooseServerGc);
    }

    /// <summary>The start-up choice for this head: the GC from the server's list, within <see cref="StartupChoiceBudget"/>.</summary>
    public static Guid? ChooseServerGc(Uri server, string token, Guid? remembered) =>
        GcStartChoice.ChooseOnServer(server, token, remembered, "linux", ClientBuild, StartupChoiceBudget);
}
