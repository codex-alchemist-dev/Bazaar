using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.SignIn;

namespace Bazaar.Client.Chat;

/// <summary>
/// Decides what a desktop head's chat connects to (doc 30, doc 28). Shared by the Linux and Windows heads. Order:
/// <list type="number">
/// <item><c>--dev-gc &lt;id&gt;</c> (for this run) and the environment (<c>BAZAAR_SERVER</c>, <c>BAZAAR_GC</c>, <c>BAZAAR_TOKEN</c>) are the dev
/// override; a complete environment always wins, and <c>--dev-gc</c> replaces <c>BAZAAR_GC</c>.</item>
/// <item>Otherwise the server is the one this build was made for (<see cref="ClientServer.Current"/>), the token is the saved session's, and the
/// group chat is chosen by <paramref name="chooseServerGc"/> (the server's default GC, or the one remembered last time when it is still a member).</item>
/// </list>
/// No saved session, no group chat to open, or an endpoint that refuses contact means null: the window opens on the Dashboard (or the sign-in
/// screen). A remembered group chat is only used on the server it was remembered for, so a saved token is never sent to another server.
/// </summary>
public static class ChatSettingsResolver
{
    /// <summary>The command-line switch that names the group chat for this run.</summary>
    public const string DevGcFlag = "--dev-gc";

    /// <summary>Label for this client's own messages when none is configured.</summary>
    public const string DefaultName = "you";

    /// <summary>
    /// Resolves the settings. <paramref name="chooseServerGc"/> receives the server address, the saved token and the group chat remembered for
    /// that server (or null), and returns the group chat to open (or null). Null means no chat is opened.
    /// </summary>
    /// <exception cref="ArgumentException">The environment or <c>--dev-gc</c> holds an invalid value.</exception>
    public static ChatConnectionSettings? Resolve(
        IReadOnlyList<string> args,
        Func<string, string?> env,
        string lastGcPath,
        ISessionStore store,
        Func<ServerEndpoint?> endpoint,
        TimeProvider time,
        Func<ISessionStore, Task<bool>> refresh,
        Func<Uri, string, Guid?, Guid?>? chooseServerGc = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(env);
        ArgumentException.ThrowIfNullOrWhiteSpace(lastGcPath);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(endpoint);

        var devGc = DevGc(args);
        // --dev-gc replaces BAZAAR_GC for this run, but only when a dev server is named too; otherwise the stored choice applies.
        var environment = devGc is { } gc && !string.IsNullOrWhiteSpace(env(ChatConnectionSettings.ServerVariable))
            ? new Func<string, string?>(name => name == ChatConnectionSettings.GcVariable ? gc.ToString("D") : env(name))
            : env;
        var fromEnv = ChatConnectionSettings.FromEnvironment(StoredSessionToken.EnvWith(environment, () => store, time, refresh));
        if (fromEnv is not null)
        {
            Remember(lastGcPath, fromEnv);
            return fromEnv;
        }

        var current = endpoint();
        if (current is null) return null;
        if (current.RefusalReason() is not null) return null;
        var server = EndpointWireClient.SocketUri(current);

        var remembered = LastGcStore.Load(lastGcPath) is { } last && string.Equals(last.Server, server.AbsoluteUri, StringComparison.Ordinal)
            ? last.GcId
            : (Guid?)null;

        // Fail closed: no token, no connection and no server call.
        var token = env(ChatConnectionSettings.TokenVariable) is { } t && !string.IsNullOrWhiteSpace(t)
            ? t.Trim()
            : StoredSessionToken.Load(store, time, refresh);
        if (string.IsNullOrWhiteSpace(token)) return null;

        var gcId = devGc ?? (chooseServerGc is null ? remembered : chooseServerGc(server, token, remembered));
        if (gcId is null) return null;

        var name = env(ChatConnectionSettings.NameVariable) is { } n && !string.IsNullOrWhiteSpace(n) ? n.Trim() : DefaultName;
        var settings = new ChatConnectionSettings(server, token, gcId.Value, name);
        Remember(lastGcPath, settings);
        return settings;
    }

    /// <summary>
    /// The settings for one group chat on the endpoint with the given token (the GC list's "open this chat"). Null when the endpoint is refused
    /// or there is no token, so nothing is sent without a credential.
    /// </summary>
    public static ChatConnectionSettings? ForGroupChat(Guid gcId, ServerEndpoint? endpoint, string? token, string? name = null)
    {
        if (endpoint is null || endpoint.RefusalReason() is not null) return null;
        if (string.IsNullOrWhiteSpace(token)) return null;
        return new ChatConnectionSettings(EndpointWireClient.SocketUri(endpoint), token.Trim(), gcId, string.IsNullOrWhiteSpace(name) ? DefaultName : name.Trim());
    }

    /// <summary>Remembers the group chat and its server, so the next start on that server opens it again. Failure is not an error.</summary>
    public static void Remember(string lastGcPath, ChatConnectionSettings settings) =>
        LastGcStore.Save(lastGcPath, new LastGcStore.Entry(settings.GcId, settings.Server.AbsoluteUri));

    /// <summary>The group chat named by <c>--dev-gc</c>, or null when the flag is absent.</summary>
    /// <exception cref="ArgumentException">The flag has no valid GUID after it.</exception>
    public static Guid? DevGc(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] != DevGcFlag) continue;
            if (i + 1 >= args.Count || !Guid.TryParse(args[i + 1], out var id))
                throw new ArgumentException($"{DevGcFlag} needs a group chat id (a GUID).", nameof(args));
            return id;
        }

        return null;
    }
}
