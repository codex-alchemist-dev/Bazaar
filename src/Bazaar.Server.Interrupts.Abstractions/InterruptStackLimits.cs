namespace Bazaar.Server.Interrupts;

/// <summary>Limits the interrupt stack enforces, shared by the store and the write route so both read one value.</summary>
public static class InterruptStackLimits
{
    /// <summary>Longest accepted reason, in characters.</summary>
    public const int MaxReasonLength = 500;
}
