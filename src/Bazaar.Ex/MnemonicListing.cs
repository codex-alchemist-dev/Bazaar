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
}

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
    public static IReadOnlyList<MnemonicListRow> Commands(IEnumerable<MnemonicAssignment> effective, MnemonicCatalog catalog, Func<string, bool> available)
    {
        ArgumentNullException.ThrowIfNull(effective);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(available);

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
            });
        }

        var listed = rows.Select(r => r.CommandId).ToHashSet(StringComparer.Ordinal);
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

    private static List<MnemonicListRow> Sort(IEnumerable<MnemonicListRow> rows) => rows
        .OrderBy(row => row.Mnemonic.StartsWith(MnemonicGrammar.NavigateVerb) ? 0 : 1)
        .ThenBy(row => row.Mnemonic, StringComparer.Ordinal)
        .ToList();
}
