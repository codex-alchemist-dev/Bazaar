using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.SignIn;

namespace Bazaar.Client.Chat;

/// <summary>
/// Reads the access token of the saved session for a desktop head, so the chat connects without a prompt (doc 32 section 5).
/// Shared by the Linux and Windows heads; each head supplies its own store and refresh.
/// </summary>
public static class StoredSessionToken
{
    /// <summary>
    /// Wraps the environment so a missing <see cref="ChatConnectionSettings.TokenVariable"/> is filled from the saved session, refreshed first
    /// when it has expired. A token in the environment always wins, and the saved token is read only when the server and group chat are set.
    /// </summary>
    public static Func<string, string?> EnvWith(
        Func<string, string?> env,
        Func<ISessionStore> store,
        TimeProvider time,
        Func<ISessionStore, Task<bool>> refresh)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(refresh);

        return name =>
        {
            var value = env(name);
            if (name != ChatConnectionSettings.TokenVariable || !string.IsNullOrWhiteSpace(value)) return value;
            if (string.IsNullOrWhiteSpace(env(ChatConnectionSettings.ServerVariable)) || string.IsNullOrWhiteSpace(env(ChatConnectionSettings.GcVariable))) return value;

            return Load(store(), time, refresh) ?? value;
        };
    }

    /// <summary>The saved access token, refreshed first when it has expired. Null when there is no session or the refresh failed.</summary>
    public static string? Load(ISessionStore sessions, TimeProvider time, Func<ISessionStore, Task<bool>> refresh)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(refresh);

        return Task.Run(async () =>
        {
            var session = await sessions.LoadAsync().ConfigureAwait(false);
            if (session is null) return null;
            if (session.AccessTokenExpiresAt > time.GetUtcNow().AddSeconds(30)) return session.AccessToken;
            return await refresh(sessions).ConfigureAwait(false) ? (await sessions.LoadAsync().ConfigureAwait(false))?.AccessToken : null;
        }).GetAwaiter().GetResult();
    }
}
