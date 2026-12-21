namespace Bazaar.Client.Focus;

/// <summary>
/// A pane view that owns a keyboard list (doc 100 section 3.3): the dashboard's decision queue, the board's cards, a Skills or Vault
/// list. The shell finds the host inside whichever pane tab is showing and drives its <see cref="Selection"/> for the panes region,
/// so every pane joins region focus the same way.
/// </summary>
public interface ISelectableHost
{
    /// <summary>The pane's keyboard list, or null while it has none (for example before its data has loaded).</summary>
    ISelectable? Selection { get; }
}
