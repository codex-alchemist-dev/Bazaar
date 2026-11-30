namespace Bazaar.Contracts.HardwareProbe;

/// <summary>
/// One merged fact about one device in a hardware profile (doc 74 section 5.1). Kind, attribute and confidence travel as their
/// stable lower-case names so a client never depends on a server enum. Values are canonical invariant text.
/// </summary>
/// <param name="Kind">Facet kind: cpu, memory, gpu, npu, disk, network, virtualization, power or thermal.</param>
/// <param name="DeviceKey">Stable device key, for example <c>gpu:pci:10de:2684</c>. Never a serial or a hostname.</param>
/// <param name="Attribute">Attribute name, for example <c>vram_bytes</c>.</param>
/// <param name="Value">Canonical invariant text of the value.</param>
/// <param name="Source">Provider source that won the merge, for example <c>windows.registry</c>.</param>
/// <param name="Confidence">imported, heuristic, reported or authoritative.</param>
public sealed record HardwareFactDto(string Kind, string DeviceKey, string Attribute, string Value, string Source, string Confidence);

/// <summary>
/// A hardware profile on the wire (doc 74 section 5.6): what a device reports about itself. A profile describes hardware only and
/// never carries content. It is a device fingerprint, so it is shown to the owner and redacted in telemetry (doc 74 section 11).
/// </summary>
/// <param name="DeviceId">The device the profile describes: <c>server</c> or a client device id.</param>
/// <param name="Version">Profile version for this device, from 1.</param>
/// <param name="DetectedAt">When the probe ran (UTC).</param>
/// <param name="DeviceClass">server, desktop, phone or tablet.</param>
/// <param name="Source">How the profile was derived, for example <c>os_probe</c> or <c>os_probe+external_report</c>.</param>
/// <param name="Facts">The merged facts.</param>
/// <param name="Notes">Probe notes (codes only), for example <c>lspci.missing</c> or <c>claim.conflict</c>.</param>
public sealed record HardwareProfileDto(
    string DeviceId,
    int Version,
    DateTimeOffset DetectedAt,
    string DeviceClass,
    string Source,
    IReadOnlyList<HardwareFactDto> Facts,
    IReadOnlyList<string> Notes);

/// <summary>One axis tier in a <see cref="TierReport"/> (doc 74 section 5.3).</summary>
/// <param name="Axis">compute, memory, graphics, accelerator, storage or virtualization.</param>
/// <param name="Tier">floor, light, standard, heavy or max.</param>
/// <param name="Overridden">True when an operator override set this tier.</param>
public sealed record AxisTierDto(string Axis, string Tier, bool Overridden);

/// <summary>
/// The tier answer for a profile (doc 74 section 5.3). <see cref="Calibrated"/> is false for the shipped table until a benchmark
/// run sets its thresholds, so a consumer can say "estimate, not benchmarked".
/// </summary>
/// <param name="DeviceId">The device the report is for.</param>
/// <param name="ProfileVersion">The profile version the tiers were computed from.</param>
/// <param name="TableVersion">Tier table version.</param>
/// <param name="Calibration">The table's calibration field: <c>uncalibrated</c> or <c>bench:&lt;report id&gt;</c>.</param>
/// <param name="Calibrated">False when <see cref="Calibration"/> is <c>uncalibrated</c>.</param>
/// <param name="DeviceClass">server, desktop, phone or tablet.</param>
/// <param name="Axes">One entry per axis.</param>
public sealed record TierReport(
    string DeviceId,
    int ProfileVersion,
    int TableVersion,
    string Calibration,
    bool Calibrated,
    string DeviceClass,
    IReadOnlyList<AxisTierDto> Axes);

/// <summary>The hardware probe routes (docs/design/74 section 5.6, <c>/api/hardware/v1</c>). Paths are rooted.</summary>
public static class HardwareProbeRoutes
{
    /// <summary>The route root.</summary>
    public const string Root = "/api/hardware/v1";

    /// <summary><c>POST</c>: a device uploads its <see cref="HardwareProfileDto"/> and gets its <see cref="TierReport"/>.</summary>
    public const string Profile = Root + "/profile";

    /// <summary><c>GET</c> template: the stored profile of one device (<see cref="HardwareProfileDto"/>). Owner only: a profile is a device fingerprint.</summary>
    public const string ProfileTemplate = Root + "/profile/{deviceId}";

    /// <summary>The read path of one device's profile.</summary>
    public static string ProfileOf(string deviceId) => $"{Root}/profile/{Uri.EscapeDataString(deviceId)}";
}

/// <summary>The body of a hardware probe error.</summary>
public sealed record HardwareProbeErrorDto(string Error);
