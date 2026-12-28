namespace Bazaar.Ex;

/// <summary>One row of the palette's mnemonic list.</summary>
public sealed record MnemonicListRow(string Mnemonic, string Title, string CommandId, MnemonicTier Tier, string Source, bool Locked, bool Alias)
{
    /// <summary>The command's other mnemonics (its aliases and leader groups), folded into this row by <see cref="MnemonicListing.Commands"/>.</summary>
    public IReadOnlyList<string> Aliases { get; init; } = [];

    /// <summary>Words the palette search also matches, such as an old mnemonic.</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];

    /// <summary>The id of the module the command comes from (<c>bazaar</c> for the shell's own).</summary>
    public string Module { get; init; } = MnemonicAssignment.BuiltInSource;

    /// <summary>False when the command cannot run here now (doc 41 principle 2); the palette marks it and does not run it.</summary>
    public bool Available { get; init; } = true;

    /// <summary>False when the command's module is not loaded in this client; such a row is never available.</summary>
    public bool Loaded { get; init; } = true;

    /// <summary>Set when the command shares its default mnemonic with another command and the person has not chosen yet (doc 41 principle 6).</summary>
    public MnemonicRowConflict? Conflict { get; init; }
}

/// <summary>A mnemonic two or more commands share, as one of their palette rows shows it (doc 41 principle 6).</summary>
/// <param name="Mnemonic">The shared mnemonic.</param>
/// <param name="With">The titles of the other commands that share it.</param>
/// <param name="Holds">True for the command that keeps the mnemonic until the person chooses.</param>
/// <param name="Parties">The ids of every command that shares it, the holder first: the choices the person picks from.</param>
public sealed record MnemonicRowConflict(string Mnemonic, IReadOnlyList<string> With, bool Holds, IReadOnlyList<string> Parties);

/// <summary>Every effective mnemonic, sorted for the palette: navigation first, then by mnemonic text.</summary>
public static class MnemonicListing
{
    public static IReadOnlyList<MnemonicListRow> Build(IEnumerable<MnemonicAssignment> effective)
    {
        ArgumentNullException.ThrowIfNull(effective);

        return Sort(effective.Select(a => new MnemonicListRow(
            a.Mnemonic,
            a.Title,
            a.CommandId,
            a.Tier,
            a.Source,
            Locked: a.Tier == MnemonicTier.CompanyLocked,
            Alias: a.Alias)));
    }

    /// <summary>
    /// The palette's rows (doc 41 principle 2, DECIDED): one row for every command the client knows, including the commands of modules that
    /// are not loaded (from <paramref name="catalog"/>). Each row carries its primary mnemonic, its aliases folded in (so an alias is never
    /// a second row), its module and whether it is available now (<paramref name="available"/>; a command of a module that is not loaded
    /// never is). A command with only alias assignments left shows its first alias as its mnemonic.
    /// </summary>
    /// <remarks>
    /// With <paramref name="conflicts"/>, each command of a tie carries <see cref="MnemonicListRow.Conflict"/> (doc 41 principle 6: "the
    /// palette shows the conflict"). With <paramref name="known"/> (the defaults), a command that has no mnemonic in force still gets a row:
    /// the one waiting in a conflict shows the shared mnemonic, and one that lost its mnemonic shows none, so it stays reachable.
    /// </remarks>
    public static IReadOnlyList<MnemonicListRow> Commands(
        IEnumerable<MnemonicAssignment> effective,
        MnemonicCatalog catalog,
        Func<string, bool> available,
        IReadOnlyList<MnemonicConflict>? conflicts = null,
        IEnumerable<MnemonicAssignment>? known = null)
    {
        ArgumentNullException.ThrowIfNull(effective);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(available);

        var shared = SharedKeys(conflicts ?? []);
        var rows = new List<MnemonicListRow>();
        foreach (var group in effective.GroupBy(a => a.CommandId, StringComparer.Ordinal))
        {
            var primary = group.FirstOrDefault(a => !a.Alias) ?? group.First();
            rows.Add(new MnemonicListRow(primary.Mnemonic, primary.Title, primary.CommandId, primary.Tier, primary.Source, primary.Tier == MnemonicTier.CompanyLocked, Alias: false)
            {
                Aliases = [.. group.Where(a => !ReferenceEquals(a, primary)).Select(a => a.Mnemonic)],
                Keywords = catalog.KeywordsOf(primary.CommandId),
                Module = catalog.ModuleOf(primary.CommandId),
                Available = available(primary.CommandId),
                Conflict = shared.GetValueOrDefault(primary.CommandId),
            });
        }

        var listed = rows.Select(r => r.CommandId).ToHashSet(StringComparer.Ordinal);
        foreach (var group in (known ?? []).Where(a => a.Tier != MnemonicTier.Person).GroupBy(a => a.CommandId, StringComparer.Ordinal))
        {
            var command = group.FirstOrDefault(a => !a.Alias) ?? group.First();
            if (!listed.Add(command.CommandId))
            {
                continue;
            }

            var conflict = shared.GetValueOrDefault(command.CommandId);
            rows.Add(new MnemonicListRow(conflict?.Mnemonic ?? string.Empty, command.Title, command.CommandId, command.Tier, command.Source, command.Tier == MnemonicTier.CompanyLocked, Alias: false)
            {
                Keywords = catalog.KeywordsOf(command.CommandId),
                Module = catalog.ModuleOf(command.CommandId),
                Available = available(command.CommandId),
                Conflict = conflict,
            });
        }

        foreach (var entry in catalog.NotLoaded.Where(e => listed.Add(e.CommandId)))
        {
            rows.Add(new MnemonicListRow(entry.Mnemonic, entry.Title, entry.CommandId, MnemonicTier.BuiltIn, entry.Module, Locked: false, Alias: false)
            {
                Aliases = entry.Aliases,
                Keywords = entry.Keywords,
                Module = entry.Module,
                Available = false,
                Loaded = false,
            });
        }

        return Sort(rows);
    }

    // Each command of a tie, with the titles of the others: the holder (the first assignment) first, then the commands waiting.
    private static Dictionary<string, MnemonicRowConflict> SharedKeys(IReadOnlyList<MnemonicConflict> conflicts)
    {
        var shared = new Dictionary<string, MnemonicRowConflict>(StringComparer.Ordinal);
        foreach (var tie in conflicts.GroupBy(c => c.Mnemonic, StringComparer.Ordinal))
        {
            var holder = tie.First().Holder;
            var parties = tie.Select(c => c.Challenger).Prepend(holder).DistinctBy(a => a.CommandId, StringComparer.Ordinal).ToList();
            var ids = parties.Select(a => a.CommandId).ToList();
            foreach (var party in parties)
            {
                var others = parties.Where(a => a.CommandId != party.CommandId).Select(a => a.Title).ToList();
                shared.TryAdd(party.CommandId, new MnemonicRowConflict(tie.Key, others, party.CommandId == holder.CommandId, ids));
            }
        }

        return shared;
    }

    // Navigation first, then by mnemonic text; a command with no mnemonic in force comes last.
    private static List<MnemonicListRow> Sort(IEnumerable<MnemonicListRow> rows) => rows
        .OrderBy(row => row.Mnemonic.Length == 0 ? 2 : row.Mnemonic.StartsWith(MnemonicGrammar.NavigateVerb) ? 0 : 1)
        .ThenBy(row => row.Mnemonic, StringComparer.Ordinal)
        .ToList();
}
