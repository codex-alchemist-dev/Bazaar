using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Chat;

/// <summary>
/// Cursor store for a chat timeline that lives in memory only. The group chat stream starts at zero on every run, so a restarted head
/// replays the messages it needs to draw instead of resuming after the saved cursor with an empty timeline. Progress is still written
/// to the saved store (never lowered), because the unread counts and last-read marks read it.
/// </summary>
/// <param name="saved">The persistent store the head passed in.</param>
public sealed class TimelineReplayCursorStore(ICursorStore saved) : ICursorStore
{
    private readonly ICursorStore _saved = saved ?? throw new ArgumentNullException(nameof(saved));
    private readonly Dictionary<string, StreamCursor> _run = [];
    private readonly Lock _gate = new();

    /// <inheritdoc />
    public StreamCursor Load(string stream)
    {
        if (!stream.StartsWith("gc:", StringComparison.Ordinal)) return _saved.Load(stream);
        lock (_gate) return _run.TryGetValue(stream, out StreamCursor? c) ? c : new StreamCursor(stream, 0, 0);
    }

    /// <inheritdoc />
    public void Save(StreamCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        if (!cursor.S.StartsWith("gc:", StringComparison.Ordinal))
        {
            _saved.Save(cursor);
            return;
        }

        lock (_gate)
        {
            _run[cursor.S] = cursor;
            StreamCursor was = _saved.Load(cursor.S);
            _saved.Save(new StreamCursor(cursor.S, Math.Max(was.After, cursor.After), Math.Max(was.EditAfter, cursor.EditAfter)));
        }
    }
}
