namespace Bazaar.Server.HardwareProbe;

/// <summary>
/// Reads the current hardware profile (doc 74 section 4). The resource ledger reads capacities only through this, never by probing
/// (Resibo's division of labour).
/// </summary>
public interface IHardwareProfileReader
{
    /// <summary>The device id of the server itself.</summary>
    public const string ServerDeviceId = "server";

    /// <summary>The latest profile of a device, or null when none was recorded: consumers treat that as unknown, never as a guess.</summary>
    Task<HardwareProfile?> CurrentAsync(string deviceId, CancellationToken ct);
}

/// <summary>Assigns tiers to a profile from a data table (doc 74 section 5.3). The seam a benchmark calibration plugs into.</summary>
public interface IHardwareTierSource
{
    /// <summary>The table version.</summary>
    int TableVersion { get; }

    /// <summary>The table's calibration: <c>uncalibrated</c> or <c>bench:&lt;report id&gt;</c>.</summary>
    string Calibration { get; }

    /// <summary>Tiers a profile. A missing fact yields <see cref="HardwareTier.Floor"/>; an override can only pin an axis, never be needed.</summary>
    TierAssessment Evaluate(HardwareProfile profile, IReadOnlyDictionary<HardwareAxis, HardwareTier> pins);
}

/// <summary>The kinds of hardware drift between two profiles of one device (doc 74 section 8.1).</summary>
public enum DriftKind
{
    /// <summary>A device appeared.</summary>
    DeviceAdded,

    /// <summary>A device is gone.</summary>
    DeviceRemoved,

    /// <summary>An attribute changed value.</summary>
    AttributeChanged,

    /// <summary>A driver version moved.</summary>
    DriverChanged,

    /// <summary>Virtualization support changed.</summary>
    VirtualizationChanged,

    /// <summary>The profile is derived from different sources.</summary>
    SourceChanged,

    /// <summary>A provider that used to return facts now returns none.</summary>
    ProbeDegraded,
}

/// <summary>Drift severity, ordered.</summary>
public enum DriftSeverity
{
    /// <summary>Informational.</summary>
    Info = 0,

    /// <summary>Warning.</summary>
    Warn = 1,

    /// <summary>Error.</summary>
    Error = 2,
}

/// <summary>
/// One drift event (doc 74 section 8.2). <see cref="Fingerprint"/> is device class, drift kind and subject, never serials or hostnames,
/// so an issue filer can dedupe.
/// </summary>
public sealed record DriftEvent(
    Guid EventId,
    string DeviceId,
    DriftKind Kind,
    DriftSeverity Severity,
    string Subject,
    string Detail,
    DateTimeOffset At,
    string Fingerprint);

/// <summary>A sink for drift events: Kodo, the issue filer and operator channels attach here (doc 74 section 8.2).</summary>
public interface IDriftEventPublisher
{
    /// <summary>Publishes one event. A sink that fails must not fail the probe: callers isolate it.</summary>
    Task PublishAsync(DriftEvent e, CancellationToken ct);
}
