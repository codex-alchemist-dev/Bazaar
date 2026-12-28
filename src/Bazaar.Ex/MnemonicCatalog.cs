using Bazaar.Contracts.Modules;

namespace Bazaar.Ex;

/// <summary>A command of a module that is not loaded in this client: what the palette shows for it (doc 41 principle 2).</summary>
public sealed record MnemonicCatalogEntry(string CommandId, string Title, string Mnemonic, string Module, IReadOnlyList<string> Aliases, IReadOnlyList<string> Keywords);

/// <summary>
/// What the palette knows about commands beyond their mnemonics (doc 41 principle 2, DECIDED: "lists every command the client knows,
/// including commands from modules that are not loaded in the current layout ... Each entry shows its mnemonic, its module and whether it
/// is currently available"): the module of each loaded command, the search keywords, the commands of the modules this head ships but did
/// not load, and whether the head can run a command now. Pure: a head builds it from its module list once at start.
/// </summary>
public sealed class MnemonicCatalog
{
    /// <summary>No module facts: every command is the shell's and available.</summary>
    public static MnemonicCatalog Empty { get; } = new();

    /// <summary>Command id to the id of the loaded module that contributed it.</summary>
    public IReadOnlyDictionary<string, string> Modules { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Command id to its search keywords.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Keywords { get; init; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    /// <summary>The commands of shipped modules that are not loaded (switched off, or refused on this host).</summary>
    public IReadOnlyList<MnemonicCatalogEntry> NotLoaded { get; init; } = [];

    /// <summary>True when the head can run the command now. The shell answers for its own commands first.</summary>
    public Func<string, bool> IsAvailable { get; init; } = static _ => true;

    /// <summary>The module id of a command; <c>bazaar</c> for the shell's own.</summary>
    public string ModuleOf(string commandId) => Modules.GetValueOrDefault(commandId) ?? MnemonicAssignment.BuiltInSource;

    /// <summary>The search keywords of a command, empty when it has none.</summary>
    public IReadOnlyList<string> KeywordsOf(string commandId) => Keywords.GetValueOrDefault(commandId) ?? [];

    /// <summary>The catalog entry of a command of a module that is not loaded, or null.</summary>
    public MnemonicCatalogEntry? NotLoadedEntry(string commandId) => NotLoaded.FirstOrDefault(e => e.CommandId == commandId);

    /// <summary>
    /// Builds the catalog from every module a head ships (<paramref name="shipped"/>) and the ids of those that loaded. Each module's
    /// commands are read by letting it register on a builder of its own, which records commands and nothing else, so a module that did not
    /// load still names its commands. A module whose registration throws adds nothing.
    /// </summary>
    public static MnemonicCatalog FromModules(IEnumerable<IClientModule> shipped, IEnumerable<string> loadedModuleIds, Func<string, bool>? isAvailable = null)
    {
        ArgumentNullException.ThrowIfNull(shipped);
        ArgumentNullException.ThrowIfNull(loadedModuleIds);
        var loaded = loadedModuleIds.ToHashSet(StringComparer.Ordinal);
        var modules = new Dictionary<string, string>(StringComparer.Ordinal);
        var keywords = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var notLoaded = new List<MnemonicCatalogEntry>();
        foreach (var module in shipped)
        {
            if (module?.Manifest is not { } manifest)
            {
                continue;
            }

            IReadOnlyList<ClientCommandContribution> commands;
            try
            {
                var builder = new ClientModuleBuilder(manifest);
                module.Register(builder);
                commands = builder.Contributions;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                continue;
            }

            foreach (var command in commands)
            {
                if (command.Keywords.Count > 0)
                {
                    keywords.TryAdd(command.Id, command.Keywords);
                }

                if (loaded.Contains(manifest.Id))
                {
                    modules.TryAdd(command.Id, manifest.Id);
                }
                else
                {
                    notLoaded.Add(new MnemonicCatalogEntry(command.Id, command.Title, command.Mnemonic, manifest.Id, command.Aliases, command.Keywords));
                }
            }
        }

        return new MnemonicCatalog
        {
            Modules = modules,
            Keywords = keywords,
            NotLoaded = [.. notLoaded.Where(e => !modules.ContainsKey(e.CommandId))],
            IsAvailable = isAvailable ?? (static _ => true),
        };
    }
}
