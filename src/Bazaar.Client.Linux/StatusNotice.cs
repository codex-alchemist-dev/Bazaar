using Avalonia.Controls;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Linux;

/// <summary>
/// The honest text a palette command produced, such as the default-app status, shown as an in-window sheet over the main window
/// (doc 101 section 6 "In-window notices"; <see cref="NoticeSheet"/>) instead of a separate OS window.
/// </summary>
internal static class StatusNotice
{
    /// <summary>
    /// Shows the notice over <paramref name="owner"/>'s content, queued behind any notice already showing. A window that is not open yet
    /// shows it once it opens. Call on the UI thread.
    /// </summary>
    public static void Show(Window owner, string title, string text) => NoticeSheet.Show(owner, title, text);
}
