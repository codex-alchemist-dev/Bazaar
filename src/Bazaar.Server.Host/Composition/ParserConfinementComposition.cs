using Bazaar.Server.Portability.Sandbox;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// Chooses the parser confinement provider for the running OS (doc 44 section 8.3, DECISIONS-LOG round 39). The neutral
/// runner never looks a provider up by name: the Host picks one here. An OS with no provider gets the neutral tree-kill-only
/// fallback, which refuses to run under <see cref="ParserSandboxOptions.RequireFullConfinement"/>.
/// </summary>
public static class ParserConfinementComposition
{
    /// <summary>The confinement provider for this host's OS.</summary>
    public static IParserConfinement ForCurrentOs()
    {
        if (OperatingSystem.IsLinux()) return LinuxParserConfinementProvider.Create();
        if (OperatingSystem.IsWindows()) return WindowsParserConfinementProvider.Create();
        return new TreeKillOnlyConfinement();
    }
}
