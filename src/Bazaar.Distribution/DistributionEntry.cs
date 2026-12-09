namespace Bazaar.Distribution;

/// <summary>
/// One shipped unit in a distribution manifest: a component or pane module a program loads. It names the assembly and the type, so a program
/// holds no C# list of features. An entry limited to an operating system stays in the manifest everywhere; <see cref="DistributionLoader"/>
/// reports whether it applies on this one.
/// </summary>
/// <param name="Type">Full name of the type, for example <c>Bazaar.Server.Souls.SoulsComponent</c>.</param>
/// <param name="Assembly">Simple name of the assembly that holds the type. The program references it, so it sits beside the program.</param>
/// <param name="Member">
/// Optional static property, field or parameterless method on <see cref="Type"/> that supplies the instance, or a sequence of instances,
/// for a type that cannot be constructed directly (for example a static pane list). Null means the public parameterless constructor.
/// </param>
/// <param name="Os">
/// Optional operating system names (<c>windows</c>, <c>linux</c>, <c>macos</c>, <c>android</c>) the entry is registered on. Null or empty
/// means every system.
/// </param>
/// <param name="Note">Optional free text for the people who read the file. No behaviour.</param>
/// <param name="Role">
/// Optional role name for an entry that is not part of the program's main module list (PROPOSED, docs/design/BAZAAR-COMPONENTS.md section 2.3):
/// <c>service</c> marks a client module that has no pane (<c>IClientServiceModule</c>). <see cref="DistributionLoader.Load{T}"/> skips every
/// entry that has a role, so existing loaders see the same list as before; <see cref="DistributionLoader.LoadRole{T}"/> loads one role.
/// </param>
public sealed record DistributionEntry(
    string Type,
    string Assembly,
    string? Member = null,
    IReadOnlyList<string>? Os = null,
    string? Note = null,
    string? Role = null)
{
    /// <summary>True when the entry is registered on the running operating system.</summary>
    public bool AppliesHere() => Os is null or { Count: 0 } || Os.Any(os => OperatingSystem.IsOSPlatform(os));
}
