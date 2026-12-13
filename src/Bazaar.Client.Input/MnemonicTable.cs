namespace Bazaar.Client.Input;

public sealed record MnemonicBinding(string Mnemonic, string CommandId);

public sealed record MnemonicTableResult(MnemonicTable? Table, IReadOnlyList<string> Errors);

/// <summary>
/// The validated set of mnemonics for one client. Built once at load; conflicts fail the load.
/// A mnemonic may be a prefix of another (for example "w" and "wc"): the router resolves
/// that by waiting for Enter, so prefixes are allowed here.
/// </summary>
public sealed class MnemonicTable
{
    /// <summary>Command id for the palette-opening mnemonic. The router handles it itself.</summary>
    public const string PaletteCommandId = "client.palette.open";

    /// <summary>'i' with nothing typed always enters Insert, so no mnemonic may start with it.</summary>
    public const char ReservedInsertKey = 'i';

    /// <summary>
    /// Keys that are motions or reserved in Normal mode (doc 100, section 3.3): a mnemonic may not begin with
    /// <c>g</c> (gg, gt, gT), <c>i</c> (Insert), <c>?</c> (which-key) or <c>:</c> (Command mode).
    /// </summary>
    public const string ReservedFirstKeys = "gi?:";

    /// <summary>
    /// Motion keys that stay legal as a first letter, but such a mnemonic can only be typed after <c>:</c>
    /// (for example <c>:kanban</c>), because in Normal mode these keys move.
    /// </summary>
    public const string CommandOnlyFirstKeys = "hjklG";

    private readonly IReadOnlyList<MnemonicBinding> _bindings;

    private MnemonicTable(string paletteMnemonic, IReadOnlyList<MnemonicBinding> bindings)
    {
        PaletteMnemonic = paletteMnemonic;
        _bindings = bindings;
    }

    public string PaletteMnemonic { get; }

    public IReadOnlyList<MnemonicBinding> Bindings => _bindings;

    public static MnemonicTableResult Create(IEnumerable<KeyStroke> paletteKeys, IEnumerable<MnemonicBinding> commands)
    {
        var errors = new List<string>();
        var paletteText = ValidateOne(paletteKeys.ToArray(), PaletteCommandId, errors);
        var all = new List<MnemonicBinding>();
        if (paletteText is not null)
        {
            all.Add(new MnemonicBinding(paletteText, PaletteCommandId));
        }

        foreach (var command in commands)
        {
            var keys = command.Mnemonic.Select(c => KeyStroke.OfChar(c)).ToArray();
            var text = ValidateOne(keys, command.CommandId, errors);
            if (text is not null)
            {
                all.Add(command with { Mnemonic = text });
            }
        }

        foreach (var group in all.GroupBy(binding => binding.Mnemonic, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            var ids = string.Join(", ", group.Select(binding => binding.CommandId));
            errors.Add($"Mnemonic '{group.Key}' is bound more than once: {ids}.");
        }

        if (errors.Count > 0)
        {
            return new MnemonicTableResult(null, errors);
        }

        return new MnemonicTableResult(new MnemonicTable(paletteText!, all), []);
    }

    /// <summary>Bindings whose mnemonic starts with the typed text, in declaration order.</summary>
    public IReadOnlyList<MnemonicBinding> CandidatesFor(string typed) =>
        _bindings.Where(binding => binding.Mnemonic.StartsWith(typed, StringComparison.Ordinal)).ToList();

    public MnemonicBinding? Exact(string typed) =>
        _bindings.FirstOrDefault(binding => string.Equals(binding.Mnemonic, typed, StringComparison.Ordinal));

    /// <summary>True when a mnemonic may not begin with this key (load-time validation fails it).</summary>
    public static bool IsReservedFirstKey(char key) => ReservedFirstKeys.Contains(key, StringComparison.Ordinal);

    /// <summary>True when a mnemonic beginning with this key is only reachable through <c>:</c> (Command mode).</summary>
    public static bool RequiresCommandPrefix(char key) => CommandOnlyFirstKeys.Contains(key, StringComparison.Ordinal);

    /// <summary>
    /// The load-time check for one mnemonic (doc 100 section 3.3, doc 27 "Local mnemonic conflicts fail at load"): the problem with
    /// <paramref name="mnemonic"/>, or null when the table can hold it. A mnemonic that begins with a reserved key
    /// (g, i, ?, :) fails; one that begins with h, j, k, l or G is legal but only reachable after <c>:</c>.
    /// </summary>
    public static string? Validate(string mnemonic, string commandId)
    {
        ArgumentNullException.ThrowIfNull(mnemonic);
        ArgumentNullException.ThrowIfNull(commandId);
        var errors = new List<string>();
        ValidateOne([.. mnemonic.Select(c => KeyStroke.OfChar(c))], commandId, errors);
        return errors.Count == 0 ? null : errors[0];
    }

    private static string? ValidateOne(KeyStroke[] keys, string commandId, List<string> errors)
    {
        var problem = Mnemonic.Validate(keys);
        if (problem is not null)
        {
            errors.Add($"Mnemonic for '{commandId}' is invalid: {problem}");
            return null;
        }

        var text = Mnemonic.ToText(keys);
        if (text[0] == ReservedInsertKey)
        {
            errors.Add($"Mnemonic '{text}' for '{commandId}' starts with the reserved Insert key '{ReservedInsertKey}'.");
            return null;
        }

        if (IsReservedFirstKey(text[0]))
        {
            errors.Add($"Mnemonic '{text}' for '{commandId}' starts with '{text[0]}', which is a motion or reserved key (one of: {ReservedFirstKeys}).");
            return null;
        }

        return text;
    }
}
