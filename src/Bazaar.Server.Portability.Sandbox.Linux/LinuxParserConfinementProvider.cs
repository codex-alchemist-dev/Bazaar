namespace Bazaar.Server.Portability.Sandbox;

/// <summary>
/// The Linux confinement provider for the portability parser child (doc 44 section 8.3). The Host registers it on Linux.
/// Nothing here falls back silently: an item the provider cannot apply is reported as not applied, so a runner that requires
/// full confinement refuses to run.
/// </summary>
public static class LinuxParserConfinementProvider
{
    /// <summary>A new Linux confinement provider. It starts no process; the runner calls <see cref="IParserConfinement.Prepare"/>.</summary>
    public static IParserConfinement Create() => new LinuxParserConfinement();
}
