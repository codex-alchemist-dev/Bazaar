using Bazaar.Degradation;
using Bazaar.Server.VmMounts.Abstractions;

namespace Bazaar.Server.VmMounts.Containment;

/// <summary>
/// The shipped <see cref="IGuestScrubber"/>: it refuses. A containment detach that reaches it still detaches the mount, then reports
/// that the guest could not be scrubbed. Replace it with an implementation over the Vms lifecycle (pause, then revert the disk).
/// </summary>
public sealed class RefusingGuestScrubber : IGuestScrubber
{
    public Task ScrubAsync(GuestScrubRequest request, CancellationToken ct) =>
        throw new InvalidOperationException(
            "No IGuestScrubber is wired: the guest still holds its profile copy. Register an implementation over the Vms lifecycle.");
}

/// <summary>
/// The default <see cref="IHardLinkProbe"/> when no OS probe module is composed: it cannot tell, so the mount scan refuses every tree that
/// holds a regular file (fail closed, doc 16 "Hard-link probes"). <see cref="Part"/> is reported to health.
/// </summary>
public sealed class UnavailableHardLinkProbe(DegradedPart part) : IHardLinkProbe
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public int? GetLinkCount(string filePath) => null;
}

/// <summary>The shipped <see cref="IMountAttachGuard"/>: it allows every Soul attach. The browser module replaces it.</summary>
public sealed class AllowAllMountAttachGuard : IMountAttachGuard
{
    public Task CheckSoulAttachAsync(Guid vmId, CancellationToken ct) => Task.CompletedTask;
}
