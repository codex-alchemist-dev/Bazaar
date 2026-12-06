namespace Bazaar.Server.VmMounts.Abstractions;

/// <summary>
/// Reports how many directory entries point at one file. A file with more than one link inside a mount tree can be a hard link to
/// something outside it, which a path check cannot see. .NET has no portable API for this, so the OS provider module supplies it
/// (<c>GetFileInformationByHandle</c> in <c>Bazaar.Server.VmMounts.Windows</c>, <c>statx</c> in <c>Bazaar.Server.VmMounts.Linux</c>). With no
/// provider composed the default is <c>UnavailableHardLinkProbe</c>, which returns null, and the mount scan then refuses (fail closed).
/// A probe never follows a final link, and answers null for a link, a missing file or any error.
/// </summary>
public interface IHardLinkProbe
{
    /// <summary>The link count of a regular file, or null when this host cannot tell. Null means unknown, never one.</summary>
    int? GetLinkCount(string filePath);
}
