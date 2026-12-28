namespace Bazaar.Client.Focus;

/// <summary>
/// A view that holds the chat draft (doc 100 section 3.1: <c>i</c> enters Insert mode "in the chat draft"). The key layer looks for the
/// shown host and asks it to take keyboard focus, so <c>i</c> lands in the draft whatever other text boxes the window has.
/// </summary>
public interface IDraftHost
{
    /// <summary>True when the draft can take keyboard focus now (shown and enabled).</summary>
    bool CanFocusDraft { get; }

    /// <summary>Moves keyboard focus into the draft. False when the draft cannot take it now (hidden or disabled).</summary>
    bool FocusDraft();
}
