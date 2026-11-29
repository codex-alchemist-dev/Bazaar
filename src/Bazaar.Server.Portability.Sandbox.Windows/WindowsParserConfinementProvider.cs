using System.Runtime.Versioning;

namespace Bazaar.Server.Portability.Sandbox;

/// <summary>
/// The Windows job-object confinement provider for the portability parser child (doc 44 section 8.3). The Host registers it on
/// Windows. This provider has not been run on a Windows host yet (see <see cref="WindowsJobObjectConfinement"/>).
/// </summary>
public static class WindowsParserConfinementProvider
{
    /// <summary>A new job-object provider. It creates no job until the runner attaches the started child.</summary>
    [SupportedOSPlatform("windows")]
    public static IParserConfinement Create() => new WindowsJobObjectConfinement();
}
