using Bazaar.Client.Calcinato.Abstractions;

namespace Bazaar.Client.Calcinato.Pty;

/// <summary>
/// Placeholder for a head or OS without a PTY backend. <see cref="IsSupported"/> is false and opening throws. Heads pick
/// it when their provider does not apply (doc 55, section 3; DECISIONS-LOG round 39).
/// </summary>
public sealed class UnsupportedPtyBackend : IPtyBackend
{
    /// <inheritdoc />
    public bool IsSupported => false;

    /// <inheritdoc />
    public IPtySession Open(TerminalSpec spec) =>
        throw new PlatformNotSupportedException("No local PTY backend exists for this operating system.");
}
