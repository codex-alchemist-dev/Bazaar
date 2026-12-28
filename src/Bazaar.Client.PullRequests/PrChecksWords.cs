using Bazaar.Contracts.GitHub;

namespace Bazaar.Client.PullRequests;

/// <summary>The words a person reads for a checks rollup. The enum name is a wire value and is never shown (doc 101 section 1.1).</summary>
public static class PrChecksWords
{
    /// <summary>The rollup as a short sentence: "Checks pass", "Checks are running", "Checks fail" or "No checks".</summary>
    public static string Sentence(PrChecksRollup checks) => checks switch
    {
        PrChecksRollup.Passing => "Checks pass",
        PrChecksRollup.Pending => "Checks are running",
        PrChecksRollup.Failing => "Checks fail",
        _ => "No checks",
    };
}
