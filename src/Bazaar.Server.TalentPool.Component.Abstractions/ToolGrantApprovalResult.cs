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

/// <summary>The outcome of a named-bundle approval: the result, and how many Released templates it covered.</summary>
/// <param name="Result">What happened.</param>
/// <param name="TemplatesCovered">Templates whose grant approval was recorded; zero unless <paramref name="Result"/> is Approved.</param>
public sealed record BundleApprovalOutcome(ToolGrantApprovalResult Result, int TemplatesCovered);
