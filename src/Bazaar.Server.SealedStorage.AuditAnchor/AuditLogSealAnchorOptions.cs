namespace Bazaar.Server.SealedStorage.AuditAnchor;

/// <summary>
/// Operator settings of the audit-log seal anchor (doc 61 "Audit-log anchor"). Bound from <c>Bazaar:SealedStorage:AnchorCoalesceWindow</c>.
/// </summary>
public sealed record AuditLogSealAnchorOptions
{
    /// <summary>The configuration key of <see cref="CoalesceWindow"/>.</summary>
    public const string CoalesceWindowKey = "Bazaar:SealedStorage:AnchorCoalesceWindow";

    /// <summary>The longest window an operator may set. A longer one would leave the chain too far behind the newest manifest.</summary>
    public static readonly TimeSpan MaxCoalesceWindow = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How many anchor rows one scope may add to the audit chain: at most one per window. The first publish after a quiet window is
    /// appended at once; later ones inside the window collapse into one trailing row holding the newest point, appended when the window ends
    /// or at shutdown. The newest point is never dropped, and the local anchor always holds it at once. Zero turns coalescing off (one row per
    /// manifest commit). Shipped default: 5 seconds.
    /// </summary>
    public TimeSpan CoalesceWindow { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Throws <see cref="ArgumentOutOfRangeException"/> for a window below zero or above <see cref="MaxCoalesceWindow"/>.</summary>
    public void Validate()
    {
        if (CoalesceWindow < TimeSpan.Zero || CoalesceWindow > MaxCoalesceWindow)
        {
            throw new ArgumentOutOfRangeException(nameof(CoalesceWindow), CoalesceWindow, $"Must be between zero and {MaxCoalesceWindow}.");
        }
    }
}
