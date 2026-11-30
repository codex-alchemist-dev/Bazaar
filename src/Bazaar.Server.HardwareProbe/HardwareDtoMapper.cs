using Bazaar.Contracts.HardwareProbe;

namespace Bazaar.Server.HardwareProbe;

/// <summary>Maps domain profiles and tiers to the wire records in <c>Bazaar.Contracts.HardwareProbe</c> and back (doc 74 section 4).</summary>
public static class HardwareDtoMapper
{
    /// <summary>The profile as a wire record.</summary>
    public static HardwareProfileDto ToDto(HardwareProfile p)
    {
        ArgumentNullException.ThrowIfNull(p);
        return new HardwareProfileDto(
            p.DeviceId, p.Version, p.DetectedAt, Name(p.DeviceClass), p.Source,
            [.. p.Facts.Select(f => new HardwareFactDto(Name(f.Kind), f.DeviceKey, f.Attribute, f.Value, f.Source, Name(f.Confidence)))],
            [.. p.Notes.Select(n => n.Code)]);
    }

    /// <summary>
    /// The profile from a client's wire record. A fact with an unknown kind or confidence is dropped, never guessed, and the profile
    /// notes it. Returns null when the device class is unknown.
    /// </summary>
    public static HardwareProfile? FromDto(HardwareProfileDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        if (!Enum.TryParse<DeviceClass>(dto.DeviceClass, true, out var deviceClass) || !Enum.IsDefined(deviceClass))
        {
            return null;
        }

        var facts = new List<MergedFact>();
        var notes = new List<ProbeNote>();
        foreach (var f in dto.Facts)
        {
            if (Enum.TryParse<FacetKind>(f.Kind, true, out var kind) && Enum.IsDefined(kind)
                && Enum.TryParse<ClaimConfidence>(f.Confidence, true, out var confidence) && Enum.IsDefined(confidence))
            {
                facts.Add(new MergedFact(kind, f.DeviceKey, f.Attribute, f.Value, f.Source, confidence));
            }
            else
            {
                notes.Add(new ProbeNote("fact.dropped", "unknown kind or confidence"));
            }
        }

        notes.AddRange(dto.Notes.Select(c => new ProbeNote(c, string.Empty)));
        return new HardwareProfile(dto.DeviceId, dto.Version, dto.DetectedAt, deviceClass, dto.Source, facts, notes);
    }

    /// <summary>The tier assessment as a wire record.</summary>
    public static TierReport ToReport(TierAssessment t)
    {
        ArgumentNullException.ThrowIfNull(t);
        return new TierReport(
            t.DeviceId, t.ProfileVersion, t.TableVersion, t.Calibration, t.Calibrated, Name(t.DeviceClass),
            [.. t.Axes.Select(a => new AxisTierDto(Name(a.Axis), Name(a.Tier), a.Overridden))]);
    }

    private static string Name<T>(T value)
        where T : struct, Enum => value.ToString().ToLowerInvariant();
}
