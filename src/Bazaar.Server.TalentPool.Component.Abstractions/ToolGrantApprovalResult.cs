namespace Bazaar.Server.TalentPool.Component;

/// <summary>What happened to a tool-grant approval attempt.</summary>
public enum ToolGrantApprovalResult
{
    /// <summary>The owner's signature was valid and the grant is recorded.</summary>
    Approved,

    /// <summary>No such template version, or it asks for no tools.</summary>
    NothingToApprove,

    /// <summary>The payload is not a Talent tool-grant action, or its hash does not cover this exact template version and tool list.</summary>
    PayloadMismatch,

    /// <summary>The owner signature was refused. The grant is not recorded.</summary>
    SignatureRefused,
}
