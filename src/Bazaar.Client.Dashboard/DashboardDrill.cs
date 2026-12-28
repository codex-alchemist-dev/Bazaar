namespace Bazaar.Client.Dashboard;

/// <summary>
/// How a decision-queue row drills into its pane or chat (doc 100 section 4) through the head's key layer. <see cref="Run"/> runs the
/// key the row shows as if the person typed it and pressed Enter, so the row's key and Enter on the row do the same thing (doc 101
/// section 1.1, "the key that acts on it"); a command the key names that nothing runs gets the head's own status-bar notice (doc 100
/// section 3.5). <see cref="Notice"/> writes the status bar for a row nothing opens. The head creates one, binds it, and hands it to the
/// pane registry with <c>PaneModuleContext.With</c>. Before it is bound, or while the key layer is not attached, <see cref="Run"/>
/// answers false and the row falls back to the pane navigator; what cannot open then goes to the log.
/// </summary>
public sealed class DashboardDrill
{
    private Func<string, bool>? _run;
    private Action<string>? _notice;

    /// <summary>Sets what <see cref="Run"/> and <see cref="Notice"/> do. A later call replaces the earlier one.</summary>
    /// <param name="run">Runs a typed key sequence, such as <c>unread</c>, as the key layer would; false when no command has it now.</param>
    /// <param name="notice">Shows a notice in the status bar.</param>
    public void Bind(Func<string, bool> run, Action<string> notice)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(notice);
        _run = run;
        _notice = notice;
    }

    /// <summary>
    /// Runs <paramref name="keys"/> through the key layer. Returns false, having run nothing, before the head bound it or when no
    /// command has that key sequence now (a remap moved it).
    /// </summary>
    public bool Run(string keys)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keys);
        return _run is { } run && run(keys);
    }

    /// <summary>Shows <paramref name="text"/> in the status bar. Returns false before the head bound it.</summary>
    public bool Notice(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (_notice is not { } notice)
        {
            return false;
        }

        notice(text);
        return true;
    }
}
