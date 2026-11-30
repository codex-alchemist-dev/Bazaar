using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Chat;

/// <summary>
/// Holds the one chat a desktop head runs at a time and replaces it when the person opens another group chat from the GC list
/// (docs/design/28-windows-client.md, GC pane). Starting or replacing a chat disposes the one before it. The head disposes this when
/// its window closes.
/// </summary>
/// <param name="settingsFor">Builds the settings for a group chat picked from the list, or null when none can be built (no session).</param>
/// <param name="cursors">The head's cursor store, shared by every chat this switch runs.</param>
/// <param name="deviceClass">Device class the server uses to pick a UI profile, such as <c>linux</c>.</param>
/// <param name="clientBuild">Build label sent in <c>hello</c>.</param>
/// <param name="dispatch">Runs an action on the UI thread.</param>
/// <param name="log">Receives one line per problem.</param>
/// <param name="remember">Called with the settings of each chat started, so the head can remember the last group chat.</param>
/// <param name="onWelcome">Optional; called with each server <c>welcome</c>.</param>
public sealed class GcChatSwitch(
    Func<Guid, ChatConnectionSettings?> settingsFor,
    ICursorStore cursors,
    string deviceClass,
    string clientBuild,
    Action<Action> dispatch,
    Action<string> log,
    Action<ChatConnectionSettings>? remember = null,
    Action<Welcome>? onWelcome = null) : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private ChatHost? _current;
    private bool _disposed;

    /// <summary>The chat now running, or null before the first one starts.</summary>
    public ChatHost? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>Starts a chat with the given settings and makes it the current one. The chat before it is stopped.</summary>
    public ChatHost Start(ChatConnectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ChatHost host;
        ChatHost? previous;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            host = ChatHost.Start(settings, cursors, deviceClass, clientBuild, dispatch, log, onWelcome);
            previous = _current;
            _current = host;
        }

        remember?.Invoke(settings);
        if (previous is not null) _ = previous.DisposeAsync().AsTask();
        return host;
    }

    /// <summary>Opens the group chat with <paramref name="gcId"/>. Returns its view model, or null when no settings can be built.</summary>
    public IChatViewModel? Open(Guid gcId)
    {
        var settings = settingsFor(gcId);
        return settings is null ? null : Start(settings).Model;
    }

    /// <summary>Stops the current chat. Safe to call more than once.</summary>
    public async ValueTask DisposeAsync()
    {
        ChatHost? current;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            current = _current;
            _current = null;
        }

        if (current is not null) await current.DisposeAsync().ConfigureAwait(false);
    }
}
