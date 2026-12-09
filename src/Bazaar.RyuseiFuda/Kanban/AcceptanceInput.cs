using Bazaar.Contracts.Kanban;

namespace Bazaar.RyuseiFuda.Kanban;

/// <summary>Turns wire or tool criterion input into <see cref="AcceptanceCriterionSpec"/> values, or says it does not fit.</summary>
internal static class AcceptanceInput
{
    /// <summary>False when the list is empty or too long, a <c>verifiedBy</c> is not <c>gate</c> or <c>reviewer</c>, or a text or step is outside the limits.</summary>
    public static bool TryParse(IReadOnlyList<KanbanCriterionInput>? input, out IReadOnlyList<AcceptanceCriterionSpec> specs)
    {
        specs = [];
        if (input is null || input.Count == 0 || input.Count > AcceptanceLimits.MaxCriteriaPerTask)
        {
            return false;
        }

        var parsed = new List<AcceptanceCriterionSpec>(input.Count);
        foreach (var item in input)
        {
            if (item is null || !TryVerifier(item.VerifiedBy, out var by))
            {
                return false;
            }

            var spec = new AcceptanceCriterionSpec(item.Text, item.Steps ?? [], by);
            if (!spec.IsValid())
            {
                return false;
            }

            parsed.Add(spec);
        }

        specs = parsed;
        return true;
    }

    public static bool TryVerifier(string? text, out AcceptanceVerifier by)
    {
        switch (text)
        {
            case "gate": by = AcceptanceVerifier.Gate; return true;
            case "reviewer": by = AcceptanceVerifier.Reviewer; return true;
            default: by = default; return false;
        }
    }
}
