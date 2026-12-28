using Bazaar.Client.Input;

namespace Bazaar.Ex;

/// <summary>The outcome of a remap or reset. A rejected request leaves the document as it was and says why.</summary>
public sealed record MnemonicRemapResult(bool Accepted, MnemonicOverrideDocument Document, string? Reason)
{
    public static MnemonicRemapResult Accept(MnemonicOverrideDocument document) => new(true, document, null);

    public static MnemonicRemapResult Reject(MnemonicOverrideDocument unchanged, string reason) => new(false, unchanged, reason);
}

/// <summary>
/// Applies one person's remap to the saved overrides. Pure: it returns the new document and the caller saves it.
/// A remap is refused when the text is not a valid mnemonic, when the command is locked by the company (the owner may
/// still change it), or when another command already uses the mnemonic. It never takes a mnemonic from another command,
/// so a remap can only add a way to reach a command, never orphan one. Moving a command back to its default drops the override.
/// </summary>
public static class MnemonicRemapper
{
    public static MnemonicRemapResult TryRemap(
        IEnumerable<MnemonicAssignment> baseAssignments,
        MnemonicOverrideDocument current,
        string commandId,
        string mnemonic,
        IEnumerable<KeyStroke> paletteKeys,
        bool actorIsOwner = false)
    {
        ArgumentNullException.ThrowIfNull(baseAssignments);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentException.ThrowIfNullOrWhiteSpace(commandId);
        ArgumentNullException.ThrowIfNull(mnemonic);
        ArgumentNullException.ThrowIfNull(paletteKeys);

        var palette = paletteKeys.ToList();
        var defaults = baseAssignments.Where(a => a.Tier != MnemonicTier.Person).ToList();
        var primary = defaults.FirstOrDefault(a => a.CommandId == commandId && !a.Alias);
        if (primary is null)
        {
            return MnemonicRemapResult.Reject(current, $"'{commandId}' is not a command you can remap.");
        }

        var problem = Mnemonic.Validate(mnemonic);
        if (problem is not null)
        {
            return MnemonicRemapResult.Reject(current, problem);
        }

        if (MnemonicTable.IsReservedFirstKey(mnemonic[0]))
        {
            return MnemonicRemapResult.Reject(current, MnemonicResolver.ReservedText(mnemonic));
        }

        if (primary.Tier == MnemonicTier.CompanyLocked && !actorIsOwner)
        {
            return MnemonicRemapResult.Reject(current, $"'{primary.Title}' is locked by your company; only the owner can change it.");
        }

        var titles = Titles(defaults);

        var holder = Effective(defaults, current, titles, actorIsOwner)
            .FirstOrDefault(a => a.Mnemonic == mnemonic && !(a.CommandId == commandId && !a.Alias));
        if (holder is not null)
        {
            return MnemonicRemapResult.Reject(current, $"'{mnemonic}' is already used by '{holder.Title}'.");
        }

        // A remap replaces the command's primary remap; the aliases it was chosen to keep in a conflict stay. Moving back to the default
        // drops the remap, unless another command's default ties on it: then the remap is the person's choice and stays.
        var others = current.Overrides.Where(o => o.CommandId != commandId || o.Alias).ToList();
        var contested = defaults.Any(a => a.CommandId != commandId && a.Mnemonic == mnemonic);
        var next = mnemonic == primary.Mnemonic && !contested
            ? others
            : [.. others, new MnemonicOverride(commandId, mnemonic)];
        var document = current with { Overrides = next };

        var resolution = MnemonicResolver.Resolve(Combine(defaults, document, titles), actorIsOwner);
        if (!resolution.IsValid || resolution.BuildTable(palette) is null)
        {
            var reason = resolution.Errors is [var first, ..]
                ? first
                : $"'{mnemonic}' conflicts with the palette or another mnemonic.";
            return MnemonicRemapResult.Reject(current, reason);
        }

        return MnemonicRemapResult.Accept(document);
    }

    /// <summary>
    /// Drops the person's remaps of a command, so its defaults apply again: its primary mnemonic and any alias the person chose it to keep
    /// in a conflict (that conflict then shows again). A command with no remap is a no-op.
    /// </summary>
    public static MnemonicRemapResult Reset(MnemonicOverrideDocument current, string commandId)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentException.ThrowIfNullOrWhiteSpace(commandId);

        var kept = current.Overrides.Where(o => o.CommandId != commandId).ToList();
        return MnemonicRemapResult.Accept(current with { Overrides = kept });
    }

    /// <summary>
    /// Drops only the person's primary remap of a command, so its default mnemonic applies again. An alias the person chose it to keep
    /// in a conflict stays (<see cref="Reset"/> drops that too). A command with no primary remap is a no-op.
    /// </summary>
    public static MnemonicRemapResult ResetPrimary(MnemonicOverrideDocument current, string commandId)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentException.ThrowIfNullOrWhiteSpace(commandId);

        var kept = current.Overrides.Where(o => o.CommandId != commandId || o.Alias).ToList();
        return MnemonicRemapResult.Accept(current with { Overrides = kept });
    }

    /// <summary>
    /// Stores the person's choice in a mnemonic conflict (doc 41 principle 6, DECIDED: "the user chooses which one keeps the mnemonic, and
    /// the choice is stored as a remap"): <paramref name="keeperCommandId"/> keeps <paramref name="mnemonic"/> as a remap of its own, so
    /// the choice outranks every default and survives a restart, and each other command of the tie loses it and needs a new mnemonic.
    /// A keeper whose tied mnemonic is an alias keeps it as an alias, so its primary mnemonic does not move. Refused, with the document
    /// unchanged, when no conflict on <paramref name="mnemonic"/> involves the keeper.
    /// </summary>
    public static MnemonicRemapResult Keep(
        IEnumerable<MnemonicAssignment> baseAssignments,
        MnemonicOverrideDocument current,
        string mnemonic,
        string keeperCommandId,
        IEnumerable<KeyStroke> paletteKeys,
        bool actorIsOwner = false)
    {
        ArgumentNullException.ThrowIfNull(baseAssignments);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentException.ThrowIfNullOrWhiteSpace(mnemonic);
        ArgumentException.ThrowIfNullOrWhiteSpace(keeperCommandId);
        ArgumentNullException.ThrowIfNull(paletteKeys);

        var defaults = baseAssignments.Where(a => a.Tier != MnemonicTier.Person).ToList();
        var titles = Titles(defaults);
        var keeper = MnemonicResolver.Resolve(Combine(defaults, current, titles), actorIsOwner).Conflicts
            .Where(c => c.Mnemonic == mnemonic)
            .SelectMany(c => new[] { c.Holder, c.Challenger })
            .FirstOrDefault(a => a.CommandId == keeperCommandId);
        if (keeper is null)
        {
            return MnemonicRemapResult.Reject(current, $"No two commands share '{mnemonic}' with '{keeperCommandId}' now, so there is nothing to choose.");
        }

        var others = current.Overrides
            .Where(o => !(o.CommandId == keeperCommandId && o.Alias == keeper.Alias && (!keeper.Alias || o.Mnemonic == mnemonic)))
            .ToList();
        var document = current with { Overrides = [.. others, new MnemonicOverride(keeperCommandId, mnemonic, keeper.Alias)] };
        var resolution = MnemonicResolver.Resolve(Combine(defaults, document, titles), actorIsOwner);
        if (!resolution.IsValid || resolution.BuildTable(paletteKeys) is null)
        {
            return MnemonicRemapResult.Reject(current, resolution.Errors is [var first, ..] ? first : $"'{mnemonic}' conflicts with the palette keys.");
        }

        return MnemonicRemapResult.Accept(document);
    }

    private static Dictionary<string, string> Titles(IEnumerable<MnemonicAssignment> defaults) => defaults
        .GroupBy(a => a.CommandId, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.First().Title, StringComparer.Ordinal);

    private static List<MnemonicAssignment> Combine(
        IReadOnlyList<MnemonicAssignment> defaults,
        MnemonicOverrideDocument document,
        IReadOnlyDictionary<string, string> titles) =>
        [.. defaults, .. PersonAssignments(defaults, document, titles)];

    /// <summary>
    /// The person-tier assignments of <paramref name="document"/>. An alias the person kept in a conflict counts only while the command
    /// still has that alias by default: a stale one would hold the key for nothing, with no way to clear it on the remap screen.
    /// </summary>
    internal static IEnumerable<MnemonicAssignment> PersonAssignments(
        IReadOnlyList<MnemonicAssignment> defaults,
        MnemonicOverrideDocument document,
        IReadOnlyDictionary<string, string> titles) =>
        FileMnemonicOverrideStore.ToAssignments(document, titles)
            .Where(a => !a.Alias || defaults.Any(d => d.Alias && d.CommandId == a.CommandId && d.Mnemonic == a.Mnemonic));

    private static IReadOnlyList<MnemonicAssignment> Effective(
        IReadOnlyList<MnemonicAssignment> defaults,
        MnemonicOverrideDocument document,
        IReadOnlyDictionary<string, string> titles,
        bool actorIsOwner) =>
        MnemonicResolver.Resolve(Combine(defaults, document, titles), actorIsOwner).Effective;
}
