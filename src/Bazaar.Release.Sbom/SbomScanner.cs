using System.Text.Json;

namespace Bazaar.Release.Sbom;

/// <summary>Scans SBOM components against the advisory source and the operator's licence policy (doc 49 section 3).</summary>
public sealed class SbomScanner(IAdvisorySource advisories, SbomOptions options) : ISbomScanner
{
    /// <inheritdoc />
    public async ValueTask<SbomScanResult> ScanAsync(IReadOnlyList<SbomComponent> components, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(components);
        var found = await advisories.FindAsync(components, cancellationToken).ConfigureAwait(false);
        var licences = new List<LicenceFinding>();
        foreach (var c in components)
        {
            var id = $"{c.Name}@{c.Version}";
            if (string.IsNullOrEmpty(c.LicenceSpdx))
            {
                licences.Add(new LicenceFinding(id, "none", "undeclared"));
            }
            else if (Tokens(c.LicenceSpdx).Any(options.DeniedLicences.Contains))
            {
                licences.Add(new LicenceFinding(id, c.LicenceSpdx, "denied"));
            }
        }

        return new SbomScanResult([.. found.OrderBy(a => a.Id, StringComparer.Ordinal)], licences);
    }

    // An expression such as "MIT OR BUSL-1.1" is split into its ids; a denied id in any position is flagged, the safe reading.
    private static IEnumerable<string> Tokens(string expression) =>
        expression.Split([' ', '(', ')', '+'], StringSplitOptions.RemoveEmptyEntries).Where(t => t is not ("AND" or "OR" or "WITH"));
}

/// <summary>
/// Reads advisories from a JSON file the operator mirrors: <c>[{"id":"CVE-1","severity":"critical","package":"Name","versions":["1.0.0"],"summary":"..."}]</c>.
/// The live advisory feed is an owner choice (OPEN in doc 49); this keeps the gate usable offline and in tests.
/// </summary>
public sealed class FileAdvisorySource(string path) : IAdvisorySource
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Advisory>> FindAsync(IReadOnlyList<SbomComponent> components, CancellationToken cancellationToken = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false));
            var result = new List<Advisory>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var package = e.GetProperty("package").GetString() ?? "";
                var versions = e.GetProperty("versions").EnumerateArray().Select(v => v.GetString()).ToHashSet(StringComparer.Ordinal);
                var severity = Enum.TryParse<AdvisorySeverity>(e.GetProperty("severity").GetString(), true, out var s) ? s : AdvisorySeverity.Unknown;
                foreach (var c in components.Where(c => string.Equals(c.Name, package, StringComparison.OrdinalIgnoreCase) && versions.Contains(c.Version)))
                {
                    result.Add(new Advisory(e.GetProperty("id").GetString() ?? "", severity, c.Name, c.Version, e.TryGetProperty("summary", out var sum) ? sum.GetString() ?? "" : ""));
                }
            }

            return result;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException)
        {
            throw new SbomException("the advisory file cannot be read: " + ex.Message);
        }
    }
}

/// <summary>The advisory source used when none is configured: it always refuses, so the gate holds instead of passing on silence.</summary>
public sealed class UnconfiguredAdvisorySource : IAdvisorySource
{
    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Advisory>> FindAsync(IReadOnlyList<SbomComponent> components, CancellationToken cancellationToken = default) =>
        throw new SbomException("no advisory source is configured");
}
