namespace Bazaar.Server.Modules.Releases;

/// <summary>
/// Release channels (doc 49 section 6). An install is on one channel at a time; switching is an audited decision.
/// The four channels of the owner decision of 2026-11-30: LTSC, Stable, Beta and Nightly (doc 49 section 6).
/// </summary>
public enum ReleaseChannel
{
    Stable,
    Beta,
    Nightly,
    Ltsc,
}
