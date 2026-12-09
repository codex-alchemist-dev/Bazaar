namespace Bazaar.Server.AuditAnomaly.Scope;

/// <summary>
/// <see cref="IAgentScopeProvider"/> from operator configuration (doc 48 section 5.6, PROPOSED). Roles grant capabilities over GCs,
/// modules and repositories while an audited read names an object type, and no doc maps one to the other yet, so the operator
/// lists the object types an agent may read. A trailing <c>*</c> matches a prefix. A principal with its own list uses only that
/// list. With no list at all every read is in scope, so the rule stays silent until the operator turns it on.
/// </summary>
public sealed class ConfiguredAgentScopeProvider(IReadOnlyList<string> allowed, IReadOnlyDictionary<string, IReadOnlyList<string>> perPrincipal) : IAgentScopeProvider
{
    public bool IsInScope(string principal, string objectType, string? objectId)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(objectType);
        var list = perPrincipal.TryGetValue(principal, out var own) ? own : allowed;
        if (list.Count == 0 && !perPrincipal.ContainsKey(principal) && allowed.Count == 0)
            return true;
        foreach (var pattern in list)
        {
            if (pattern.EndsWith('*') ? objectType.StartsWith(pattern[..^1], StringComparison.Ordinal) : string.Equals(pattern, objectType, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    public static IReadOnlyList<string> Parse(string? csv) =>
        string.IsNullOrWhiteSpace(csv) ? [] : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
