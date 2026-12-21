namespace Bazaar.Client.Focus;

/// <summary>
/// A list of items inside one region that the keyboard can move through (doc 100 section 3.3): rail rows, chat messages, board cards,
/// list rows. The region map drives it with <c>j</c>, <c>k</c>, <c>gg</c>, <c>G</c> and <c>Enter</c>; it knows nothing about keys.
/// </summary>
public interface ISelectable
{
    /// <summary>How many items there are now.</summary>
    int Count { get; }

    /// <summary>The selected item's index, or -1 when nothing is selected.</summary>
    int Selected { get; }

    /// <summary>Selects the item at <paramref name="index"/> (0 to <see cref="Count"/> - 1) and brings it into view.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1716", Justification = "Select is the shared contract name the shell, rail and board code against; the client is C# only.")]
    void Select(int index);

    /// <summary>Opens or runs the selected item (<c>Enter</c>). Does nothing when nothing is selected.</summary>
    void Activate();

    /// <summary>Raised when the items or the selection change.</summary>
    event EventHandler? Changed;
}
