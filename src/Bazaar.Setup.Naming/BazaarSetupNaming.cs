using Cdax.Setup;

namespace Bazaar.Setup.Naming;

/// <summary>
/// The one naming composition object Bazaar passes to Module.Setup (owner decision via coordinator, 2026-11-30). Bazaar keeps its
/// own names so its behaviour does not change. Call sites use <see cref="Options"/> and nothing else; the same instance is used
/// for every call in one process.
/// </summary>
public static class BazaarSetupNaming
{
    /// <summary>The Bazaar values for every Module.Setup naming option.</summary>
    public static SetupNamingOptions Options { get; } = new()
    {
        ModulePrefix = "Bazaar",
        ConfigFileName = "bazaar-setup.json",
        SecretScheme = "secret://bazaar/",
        EnvironmentPrefix = "BAZAAR__SETUP__",
        TemplateHashHeader = "bazaar-template-hash/v1",
    };

    /// <summary>
    /// The Bazaar value for <c>GitTemplateOptions.CacheRoot</c>. It is a plain string here because <c>GitTemplateOptions</c> lives in
    /// Cdax.Setup, and this project depends only on Cdax.Setup.Abstractions.
    /// </summary>
    public const string GitTemplateCacheRoot = "bazaar-template-cache";
}
