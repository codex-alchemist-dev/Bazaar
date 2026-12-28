using Avalonia.Controls;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Chat.Avalonia;

namespace Bazaar.Client.Chat;

/// <summary>
/// Decorates the head's <see cref="IChatViewFactory"/> so every chat view it builds (docs/design/27, GC message pipeline):
/// <list type="bullet">
/// <item>opens an edited message's versions from <paramref name="history"/> when the person opens its "edited" marker (item 1), in the
/// chat's <see cref="MessageVersionsSheet"/>;</item>
/// <item>groups messages by the person's <c>client.gc.group_window_min</c> (item 2), read through <paramref name="groupWindow"/> each time a
/// view is built, so a changed setting applies to the next chat opened.</item>
/// </list>
/// </summary>
/// <param name="inner">The factory that builds the view.</param>
/// <param name="history">Where versions come from; null leaves the marker without a history.</param>
/// <param name="groupWindow">The group window setting; null keeps the view's default.</param>
public sealed class ConfiguredChatViewFactory(IChatViewFactory inner, IMessageHistorySource? history, Func<TimeSpan>? groupWindow) : IChatViewFactory
{
    private readonly IChatViewFactory _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    /// <summary>
    /// Builds the decorator over the head's server endpoint: versions over <c>GET gc/{gc}/messages/{id}/versions</c> with the endpoint's
    /// credential, read on each request (<see cref="HttpMessageHistorySource"/>).
    /// </summary>
    public static ConfiguredChatViewFactory ForEndpoint(IChatViewFactory inner, ServerEndpoint endpoint, Func<TimeSpan>? groupWindow)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new(inner, HttpMessageHistorySource.Create(endpoint), groupWindow);
    }

    /// <inheritdoc />
    public Control Create(IChatViewModel chat)
    {
        Control view = _inner.Create(chat);
        if (view is not ChatView chatView) return view;
        if (groupWindow is not null) chatView.GroupWindow = groupWindow();
        if (history is not null) MessageVersions.Attach(chatView, history);
        return view;
    }
}

/// <summary>Answers a chat view's <see cref="ChatView.VersionsRequested"/> with the message's versions from an <see cref="IMessageHistorySource"/>.</summary>
public static class MessageVersions
{
    /// <summary>Wires <paramref name="view"/> so a request for versions opens the sheet and fills it from <paramref name="source"/>.</summary>
    public static void Attach(ChatView view, IMessageHistorySource source)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(source);
        view.VersionsRequested += async (_, e) => await ShowAsync(view, e.Line, source, CancellationToken.None).ConfigureAwait(true);
    }

    /// <summary>
    /// Opens the versions sheet for <paramref name="line"/> on <paramref name="view"/> and fills it: every version oldest first, a note when
    /// the server has none for the viewer, or a note that says what to do when they could not be fetched. Call on the UI thread; never throws
    /// for a failed fetch.
    /// </summary>
    public static async Task<MessageVersionsSheet> ShowAsync(ChatView view, ChatLine line, IMessageHistorySource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(source);
        var sheet = view.ShowVersions(line);
        if (line.GcId == Guid.Empty || line.MessageId == Guid.Empty)
        {
            sheet.ShowNote(MessageVersionsSheet.NoHistoryText);
            return sheet;
        }

        MessageHistory? history;
        try
        {
            history = await source.GetHistoryAsync(line.GcId, line.MessageId, cancellationToken).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Any source may fail in its own way (a disposed client at sign-out, a refused request); the sheet says so instead of the
            // UI thread meeting an unhandled exception from the event handler.
            if (!sheet.IsClosed) sheet.ShowNote(MessageVersionsSheet.FailedText);
            return sheet;
        }

        // The person may have closed the sheet, or opened another message's, while this one loaded.
        if (sheet.IsClosed) return sheet;
        if (history is null) sheet.ShowNote(MessageVersionsSheet.NoHistoryText);
        else sheet.ShowHistory(history, view.Clock.GetUtcNow(), view.Clock.LocalTimeZone);
        return sheet;
    }
}
