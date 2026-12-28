namespace Bazaar.Client.Focus;

/// <summary>
/// The focusable regions of the desktop shell (doc 100 section 2, "Regions"), in their logical left-to-right order. <c>h</c> and
/// <c>l</c> walk this order; the numeric values are that order and must not be renumbered.
/// </summary>
public enum FocusRegion
{
    /// <summary>The GC rail on the left.</summary>
    Rail,

    /// <summary>The active chat in the centre (or the PR or code view that replaces it).</summary>
    Chat,

    /// <summary>The pane area on the right: the tab strip over one pane.</summary>
    Panes,
}
