using Bazaar.Contracts.HardwareProbe;

namespace Bazaar.Client.HardwareProbe;

/// <summary>
/// Merges facet claims into a profile (docs/design/74 section 5.1). For each <c>(kind, device, attribute)</c> the claim with the highest
/// confidence wins outright; nothing is averaged and a lower claim is never a tiebreak. Disagreement is not an error: it is recorded as the
/// note <c>claim.conflict</c>. An attribute with no claim stays absent, so a consumer reads it as unknown, never as a guessed number.
/// </summary>
public static class ProfileMerger
{
    /// <summary>The note code for two claims that disagree.</summary>
    public const string ClaimConflict = "claim.conflict";

    public static HardwareProfileDto Merge(
        IEnumerable<FacetResult> results,
        string deviceId,
        string deviceClass,
        int version,
        DateTimeOffset detectedAt)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceClass);

        var notes = new SortedSet<string>(StringComparer.Ordinal);
        var winners = new Dictionary<(string, string, string), FacetClaim>();
        foreach (var result in results)
        {
            foreach (var note in result.Notes)
            {
                notes.Add(note.Code);
            }

            foreach (var claim in result.Claims)
            {
                var key = (claim.Kind, claim.DeviceKey, claim.Attribute);
                if (!winners.TryGetValue(key, out var held))
                {
                    winners[key] = claim;
                    continue;
                }

                if (!string.Equals(held.Value, claim.Value, StringComparison.Ordinal))
                {
                    notes.Add(ClaimConflict);
                }

                if (claim.Confidence > held.Confidence)
                {
                    winners[key] = claim;
                }
            }
        }

        var facts = winners.Values
            .OrderBy(c => c.Kind, StringComparer.Ordinal)
            .ThenBy(c => c.DeviceKey, StringComparer.Ordinal)
            .ThenBy(c => c.Attribute, StringComparer.Ordinal)
            .Select(c => new HardwareFactDto(c.Kind, c.DeviceKey, c.Attribute, c.Value, c.Source, c.Confidence.ToString().ToLowerInvariant()))
            .ToList();
        return new HardwareProfileDto(deviceId, version, detectedAt, deviceClass, "os_probe", facts, [.. notes]);
    }
}
