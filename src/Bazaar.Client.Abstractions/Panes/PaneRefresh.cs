namespace Bazaar.Client.Abstractions.Panes;

/// <summary>
/// Lets one pane ask a head to re-read another pane's model from the server, so a command in one pane shows in the pane it changed
/// without the person reopening it. The layout registers a reload for each live pane it built; a command pane calls
/// <see cref="RefreshAsync"/> after the server applied a change. A kind nothing registered for is a no-op.
/// </summary>
public sealed class PaneRefresh
{
    private readonly object _gate = new();
    private readonly Dictionary<string, List<Func<Task>>> _reloads = new(StringComparer.Ordinal);

    /// <summary>Registers a reload for panes of <paramref name="kind"/>. Called once per live pane the layout builds.</summary>
    public void Register(string kind, Func<Task> reload)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        ArgumentNullException.ThrowIfNull(reload);
        lock (_gate)
        {
            if (!_reloads.TryGetValue(kind, out var list))
            {
                _reloads[kind] = list = [];
            }

            list.Add(reload);
        }
    }

    /// <summary>Reloads every registered pane of <paramref name="kind"/>. A failing reload is reported by its owner and does not stop the others.</summary>
    public async Task RefreshAsync(string kind)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        Func<Task>[] reloads;
        lock (_gate)
        {
            reloads = _reloads.TryGetValue(kind, out var list) ? [.. list] : [];
        }

        foreach (var reload in reloads)
        {
            try
            {
                await reload().ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The reload reports its own failure; one pane failing must not stop the next.
            }
        }
    }
}
