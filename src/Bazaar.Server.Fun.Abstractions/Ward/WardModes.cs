namespace Bazaar.Server.Fun.Ward;

/// <summary><c>ward.admission_mode</c> values.</summary>
public enum WardAdmissionMode
{
    /// <summary>Any deterministic trigger admits the agent.</summary>
    Automatic,

    /// <summary>Only the owner admits.</summary>
    OwnerOnly,
}

/// <summary><c>ward.discharge_by</c> values.</summary>
public enum WardDischargeBy
{
    /// <summary>Only the owner discharges.</summary>
    Owner,

    /// <summary>The owner, or a reviewer with no tie to the failure and no taint.</summary>
    OwnerOrCleanReviewer,
}
