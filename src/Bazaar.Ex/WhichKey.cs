using Bazaar.Client.Input;

namespace Bazaar.Ex;

/// <summary>One line of the which-key list: the keys to press (shown in mono) and what they do, in sentence case.</summary>
public sealed record WhichKeyEntry(string Keys, string Label);

/// <summary>A titled group of which-key lines.</summary>
public sealed record WhichKeySection(string Heading, IReadOnlyList<WhichKeyEntry> Entries);

/// <summary>What the which-key overlay shows: a title and its groups.</summary>
public sealed record WhichKeySheet(string Title, IReadOnlyList<WhichKeySection> Sections);

/// <summary>
/// Builds the which-key list (doc 100 section 3.2) from the command registry: each command's mnemonic, so a module's commands appear
/// with no code here. Pure: no UI types and no timers; the head decides when to show it.
/// </summary>
public static class WhichKey
{
    /// <summary>The title of the palette in the lists.</summary>
    public const string PaletteTitle = "Command palette";

    /// <summary>
    /// The list after a pending leader sequence: the next keys the registry allows after <paramref name="typed"/> (which starts with
    /// Space), each with what it runs; several commands behind one key are named together. <c>?</c> always lists every key.
    /// </summary>
    public static WhichKeySheet ForPrefix(string typed, IReadOnlyList<MnemonicBinding> candidates, IReadOnlyList<MnemonicAssignment> effective, char leader = ' ')
    {
        ArgumentNullException.ThrowIfNull(typed);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(effective);

        var entries = new List<WhichKeyEntry>();
        var bareLeader = typed == " ";
        var groups = candidates
            .Where(c => c.Mnemonic.Length > typed.Length && c.Mnemonic.StartsWith(typed, StringComparison.Ordinal))
            .GroupBy(c => c.Mnemonic[typed.Length])
            .OrderBy(g => bareLeader ? GroupRank(g.Key) : 0);
        foreach (var group in groups)
        {
            var titles = group.Select(c => TitleOf(c.CommandId, effective)).Distinct(StringComparer.Ordinal).ToList();
            var name = bareLeader && titles.Count > 1 ? NavigationDefaults.LeaderGroupNames.FirstOrDefault(n => n.Key == group.Key).Name : null;
            entries.Add(new WhichKeyEntry(KeyLabel(group.Key.ToString(), leader), name ?? JoinTitles(titles)));
        }

        entries.Add(new WhichKeyEntry("?", "All keys"));
        return new WhichKeySheet("After " + KeyLabel(typed, leader), [new WhichKeySection(string.Empty, entries)]);
    }

    /// <summary>
    /// A command group as a list (Bazaar.Windows.md section 4: <c>w</c> opens the window menu): the primary mnemonic of every command in
    /// <paramref name="members"/>, with its full keys, so the person reads what to type next.
    /// </summary>
    public static WhichKeySheet ForGroup(string title, IEnumerable<MnemonicAssignment> members, char leader = ' ')
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(members);
        var entries = members
            .Where(a => !a.Alias)
            .OrderBy(a => a.Mnemonic, StringComparer.Ordinal)
            .Select(a => new WhichKeyEntry(Typable(a.Mnemonic, leader), a.Title))
            .ToList();
        return new WhichKeySheet(title, [new WhichKeySection(string.Empty, entries)]);
    }

    /// <summary>
    /// The full list, shown at once on <c>?</c>: the motions and modes of doc 100 section 3.3, then every command's primary mnemonic.
    /// A mnemonic that starts with a motion key is listed with its <c>:</c> prefix (<c>:kanban</c>), because that is how it is typed.
    /// </summary>
    public static WhichKeySheet ForAll(IReadOnlyList<MnemonicAssignment> effective, string paletteKeys, char leader = ' ')
    {
        ArgumentNullException.ThrowIfNull(effective);
        ArgumentNullException.ThrowIfNull(paletteKeys);

        WhichKeyEntry[] move =
        [
            new("h  l", "Previous or next region"),
            new("j  k", "Down or up in the list"),
            new("gg  G", "First or last item"),
            new("gt  gT", "Next or previous tab"),
            new("Enter", "Open the selected item"),
            new("Esc", "Clear the region"),
        ];
        WhichKeyEntry[] modes =
        [
            new("i", "Write in the chat"),
            new(":", "Type a command"),
            new(KeyLabel(" ", leader), "Leader"),
            new(KeyLabel(paletteKeys, leader), PaletteTitle),
        ];
        var commands = effective
            .Where(a => !a.Alias)
            .OrderBy(a => a.Mnemonic, StringComparer.Ordinal)
            .Select(a => new WhichKeyEntry(Typable(a.Mnemonic, leader), a.Title))
            .ToList();

        List<WhichKeySection> sections = [new("Move", move), new("Modes", modes)];
        if (commands.Count > 0)
        {
            sections.Add(new WhichKeySection("Commands", commands));
        }

        return new WhichKeySheet("Keys", sections);
    }

    /// <summary>
    /// How a key sequence reads on a chip: a space is the leader, the word <c>Space</c> by default, so <c>"  "</c> reads <c>Space Space</c>.
    /// With a punctuation leader from the settings (<paramref name="leader"/>) the space reads as that key, the one the person presses.
    /// </summary>
    public static string KeyLabel(string keys, char leader = ' ')
    {
        ArgumentNullException.ThrowIfNull(keys);
        var parts = new List<string>();
        var run = new System.Text.StringBuilder();
        foreach (var c in keys)
        {
            if (c != ' ')
            {
                run.Append(c);
                continue;
            }

            if (run.Length > 0)
            {
                parts.Add(run.ToString());
                run.Clear();
            }

            parts.Add(leader == ' ' ? "Space" : leader.ToString());
        }

        if (run.Length > 0)
        {
            parts.Add(run.ToString());
        }

        return string.Join(' ', parts);
    }

    /// <summary>
    /// A mnemonic as the person types it in Normal mode: with a <c>:</c> in front when its first key is a motion (<c>h j k l G</c>),
    /// so <c>kanban</c> reads <c>:kanban</c> (doc 100 section 3.3).
    /// </summary>
    public static string Typable(string mnemonic, char leader = ' ')
    {
        ArgumentNullException.ThrowIfNull(mnemonic);
        return mnemonic.Length > 0 && MnemonicTable.RequiresCommandPrefix(mnemonic[0]) ? ":" + mnemonic : KeyLabel(mnemonic, leader);
    }

    /// <summary>The title of a command in the registry; the palette has its own name.</summary>
    public static string TitleOf(string commandId, IReadOnlyList<MnemonicAssignment> effective)
    {
        ArgumentNullException.ThrowIfNull(commandId);
        ArgumentNullException.ThrowIfNull(effective);
        if (commandId == MnemonicTable.PaletteCommandId)
        {
            return PaletteTitle;
        }

        return effective.FirstOrDefault(a => a.CommandId == commandId)?.Title ?? commandId;
    }

    // After a bare Space the doc's groups come first, in its order (g, w, t, then p), then the palette key and anything a module added.
    private static int GroupRank(char key)
    {
        for (var i = 0; i < NavigationDefaults.LeaderGroupNames.Count; i++)
        {
            if (NavigationDefaults.LeaderGroupNames[i].Key == key)
            {
                return i;
            }
        }

        return key switch
        {
            'p' => NavigationDefaults.LeaderGroupNames.Count,
            ' ' => NavigationDefaults.LeaderGroupNames.Count + 1,
            _ => NavigationDefaults.LeaderGroupNames.Count + 2,
        };
    }

    // "Create board", "Create board and Pin card", "Create board, Pin card and 2 more".
    private static string JoinTitles(List<string> titles) => titles.Count switch
    {
        1 => titles[0],
        2 => $"{titles[0]} and {titles[1]}",
        3 => $"{titles[0]}, {titles[1]} and {titles[2]}",
        _ => $"{titles[0]}, {titles[1]} and {titles.Count - 2} more",
    };
}
