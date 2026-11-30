using System.Collections.ObjectModel;
using System.ComponentModel;

namespace Bazaar.Client.Chat.Abstractions;

/// <summary>One entry on the GC rail: a GC the person can switch to.</summary>
/// <param name="Id">The GC id.</param>
/// <param name="Name">Display name of the GC.</param>
/// <param name="Unread">Unread messages; zero shows no count.</param>
public sealed record GcRailItem(Guid Id, string Name, int Unread = 0)
{
    /// <summary>Up to two capital letters for the rail button.</summary>
    public string Initials
    {
        get
        {
            string[] words = Name.Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return "?";
            return (words.Length == 1 ? words[0][..Math.Min(2, words[0].Length)] : $"{words[0][0]}{words[1][0]}").ToUpperInvariant();
        }
    }

    public bool HasUnread => Unread > 0;
}

/// <summary>
/// The GC rail's state: the GCs to list and the selected one (docs/design/41, section 4.9). It holds what it is given and calls no
/// server; a head fills <see cref="Items"/> (later from <c>IGcListSource</c>) and reacts to <see cref="SelectedChanged"/>.
/// </summary>
public sealed class GcRailViewModel : INotifyPropertyChanged
{
    private GcRailItem? _selected;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after <see cref="Selected"/> changed.</summary>
    public event EventHandler? SelectedChanged;

    public ObservableCollection<GcRailItem> Items { get; } = [];

    /// <summary>The selected entry, or null. Set from the view when the person picks one.</summary>
    public GcRailItem? Selected
    {
        get => _selected;
        set
        {
            if (Equals(_selected, value)) return;
            _selected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
            SelectedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Selects the entry with <paramref name="id"/>; clears the selection when none matches.</summary>
    public void Select(Guid id) => Selected = Items.FirstOrDefault(i => i.Id == id);
}
