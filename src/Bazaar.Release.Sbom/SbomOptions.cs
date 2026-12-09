using Microsoft.Extensions.Configuration;

namespace Bazaar.Release.Sbom;

/// <summary>
/// Operator settings under <c>Bazaar:Release:Sbom</c> (doc 49 section 3, format choices PLANNED). Every value has a safe shipped default.
/// A setting may tighten the gate, never loosen it below a critical block.
/// </summary>
public sealed class SbomOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:Release:Sbom";

    /// <summary>The product name written into the SBOM. Default <c>bazaar</c>.</summary>
    public string ProductName { get; init; } = "bazaar";

    /// <summary>Folders that hold restore output (<c>project.assets.json</c>), searched recursively. Empty means no graph, so no SBOM.</summary>
    public IReadOnlyList<string> AssetsRoots { get; init; } = [];

    /// <summary>Licences (SPDX ids) the operator refuses to ship. The default list is the source-available licences that conflict with AGPL.</summary>
    public IReadOnlySet<string> DeniedLicences { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SSPL-1.0", "BUSL-1.1", "Elastic-2.0", "Commons-Clause" };

    /// <summary>True to treat a component with no declared licence as a blocking licence finding. Default false: it is reported, not blocked.</summary>
    public bool BlockUndeclaredLicence { get; init; }

    /// <summary>The lowest severity that blocks promotion: <see cref="AdvisorySeverity.Critical"/> (the floor) or <see cref="AdvisorySeverity.High"/>.</summary>
    public AdvisorySeverity BlockAtOrAbove { get; init; } = AdvisorySeverity.Critical;

    /// <summary>True (default) to hold a build that has no stored SBOM. A build with no SBOM was published without one, which the feed already refuses.</summary>
    public bool RequireSbom { get; init; } = true;

    /// <summary>A JSON file of advisories the operator mirrors (see <see cref="FileAdvisorySource"/>). Empty means no source is configured.</summary>
    public string? AdvisoryFile { get; init; }

    /// <summary>Reads the section and validates it.</summary>
    public static SbomOptions Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var s = configuration.GetSection(SectionName);
        var denied = s.GetSection("DeniedLicences").GetChildren().Select(c => c.Value).OfType<string>().Where(v => v.Length > 0).ToArray();
        var options = new SbomOptions
        {
            ProductName = s["ProductName"] is { Length: > 0 } p ? p : "bazaar",
            AssetsRoots = [.. s.GetSection("AssetsRoots").GetChildren().Select(c => c.Value).OfType<string>().Where(v => v.Length > 0)],
            DeniedLicences = denied.Length > 0 ? new HashSet<string>(denied, StringComparer.OrdinalIgnoreCase) : new SbomOptions().DeniedLicences,
            BlockUndeclaredLicence = bool.TryParse(s["BlockUndeclaredLicence"], out var u) && u,
            BlockAtOrAbove = Enum.TryParse<AdvisorySeverity>(s["BlockAtOrAbove"], true, out var sev) ? sev : AdvisorySeverity.Critical,
            RequireSbom = !bool.TryParse(s["RequireSbom"], out var r) || r,
            AdvisoryFile = s["AdvisoryFile"] is { Length: > 0 } f ? f : null,
        };
        options.Validate();
        return options;
    }

    /// <summary>Throws <see cref="ArgumentException"/> when a value is outside what the floor allows.</summary>
    public void Validate()
    {
        if (BlockAtOrAbove is not (AdvisorySeverity.Critical or AdvisorySeverity.High))
        {
            throw new ArgumentException("BlockAtOrAbove may be High or Critical; a setting cannot loosen the critical block.", nameof(BlockAtOrAbove));
        }
    }
}
