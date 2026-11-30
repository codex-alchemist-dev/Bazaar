using Bazaar.Contracts.Wire;

namespace Bazaar.Server.Layout;

/// <summary>What a contribution is asked to build a profile for.</summary>
/// <param name="DeviceClass">The device class, for example <c>windows</c> or <c>android</c>.</param>
/// <param name="PrincipalId">The person the profile is for.</param>
public sealed record UiProfileContext(string DeviceClass, string PrincipalId);

/// <summary>
/// What one module adds to a profile (doc 02, server-driven layout). Every list may be empty. A contribution never adds GC
/// content, message bodies or counters: the client caches the profile for an offline cold start (doc 27).
/// </summary>
/// <param name="Variants">Extra or replacement layouts, keyed by their posture. A later contribution wins for the same posture.</param>
/// <param name="StartScreen">Start-screen widgets.</param>
/// <param name="Navigation">Navigation entries.</param>
/// <param name="Commands">Palette commands.</param>
/// <param name="Overrides">Per-device layout and theme overrides.</param>
/// <param name="Preferences">Person preferences, canonical string values.</param>
public sealed record UiContribution(
    IReadOnlyList<UiVariant>? Variants = null,
    IReadOnlyList<UiWidget>? StartScreen = null,
    IReadOnlyList<UiNavItem>? Navigation = null,
    IReadOnlyList<UiCommand>? Commands = null,
    IReadOnlyList<UiSetting>? Overrides = null,
    IReadOnlyList<UiSetting>? Preferences = null);

/// <summary>
/// The port a module registers (any number) to add to the server-driven profile. The layout module merges them in registration
/// order. A module that is not installed contributes nothing and the profile still builds (degrade, never fail).
/// </summary>
public interface IUiProfileContribution
{
    /// <summary>A stable, unique id used in health output and in tie-breaks.</summary>
    string Id { get; }

    /// <summary>Returns this module's part of the profile.</summary>
    ValueTask<UiContribution> ContributeAsync(UiProfileContext context, CancellationToken cancellationToken);
}

/// <summary>Builds the merged profile for a person and device class.</summary>
public interface IUiProfileProvider
{
    /// <summary>Builds the profile. The revision rises whenever the content changes.</summary>
    ValueTask<UiProfile> GetAsync(UiProfileContext context, CancellationToken cancellationToken);
}
