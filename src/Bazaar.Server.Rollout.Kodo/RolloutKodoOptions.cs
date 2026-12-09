using System.Reflection;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Rollout.Kodo;

/// <summary>
/// What the Kodo adapter needs to know about this server (setting section <c>Bazaar:Rollout:Kodo</c>). Both values describe the local install,
/// so the adapter can tell whether the halted build runs here and which ring this install is in.
/// </summary>
/// <param name="InstallId">This install's id as the update feed's <c>install</c> query sends it. Without it the adapter reports no data and requests no rollback.</param>
/// <param name="Version">The running build's version. Defaults to the entry assembly's informational version without the commit suffix.</param>
public sealed record RolloutKodoOptions(string? InstallId, string? Version)
{
    /// <summary>The settings section.</summary>
    public const string SectionName = "Bazaar:Rollout:Kodo";

    /// <summary>Reads the section. Blank values read as absent.</summary>
    public static RolloutKodoOptions Read(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        return new RolloutKodoOptions(Blank(section["InstallId"]), Blank(section["Version"]) ?? RunningVersion());
    }

    internal static string? RunningVersion()
    {
        string? informational = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(informational))
        {
            return null;
        }

        int plus = informational.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? informational : informational[..plus];
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
