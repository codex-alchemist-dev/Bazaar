using Bazaar.Server.Gateway.Policy;

namespace Bazaar.Contracts.Gateway;

/// <summary>
/// After-the-call check for delegated (<c>custom/*</c>) routes, where the upstream picks the model and Bazaar cannot
/// block a wrong pick beforehand (doc 05). A served model, or any hop in the fallback trail, outside the route's
/// expected set is a violation; the caller suspends the route and raises an admin alert.
/// </summary>
/// <remarks>Takes the expected set rather than the route, so this contract assembly holds no gateway record types.</remarks>
public static class DelegatedRouteAudit
{
    public static IReadOnlyList<string> Violations(IReadOnlyList<string> expectedSet, string? servedModel, IEnumerable<string>? fallbackTrail = null)
    {
        ArgumentNullException.ThrowIfNull(expectedSet);
        var seen = new List<string>();
        if (servedModel is not null)
        {
            seen.Add(servedModel);
        }

        if (fallbackTrail is not null)
        {
            seen.AddRange(fallbackTrail);
        }

        var violations = seen.Where(model => !InExpectedSet(expectedSet, model)).Distinct(StringComparer.Ordinal).ToList();
        if (servedModel is null)
        {
            violations.Add("(no served model reported)");
        }

        return violations;
    }

    private static bool InExpectedSet(IReadOnlyList<string> expectedSet, string model) =>
        expectedSet.Any(e => string.Equals(e, model, StringComparison.Ordinal)
            || (ModelRef.TryParse(e, out var expected) && string.Equals(expected.ModelId, model, StringComparison.Ordinal)));
}
