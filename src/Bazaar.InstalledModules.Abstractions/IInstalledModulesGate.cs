namespace Bazaar.InstalledModules;

/// <summary>
/// A check the install service makes before it commits a change to the install set (and when it previews one). Any number may be registered;
/// a change goes ahead only when every gate allows it, so a module can block installs and uninstalls (for example while an incident freezes
/// risky changes) without the install module knowing why. A blocked change commits nothing and the preview says why. A gate that throws
/// fails the change (fail closed).
/// </summary>
public interface IInstalledModulesGate
{
    /// <summary>Returns null when changes may go ahead, or a short reason code (never content) when they are blocked.</summary>
    string? Refusal();
}
