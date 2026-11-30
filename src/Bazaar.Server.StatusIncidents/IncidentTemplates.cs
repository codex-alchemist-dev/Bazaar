using Bazaar.Server.StatusIncidents.Abstractions;

namespace Bazaar.Server.StatusIncidents;

/// <summary>
/// The only text a Kodo-derived draft or the policy may carry (doc 77 section 6.2): built from fixed templates and the public component
/// names. No Kodo title, timeline entry, log line or probe id is ever copied.
/// </summary>
public static class IncidentTemplates
{
    public const string Title = "Service disruption";

    public static string Investigating(IEnumerable<string> componentNames) =>
        $"We are investigating a problem affecting {Join(componentNames)}.";

    public static string Resolved(IEnumerable<string> componentNames) =>
        $"The problem affecting {Join(componentNames)} has been resolved.";

    /// <summary>True when <paramref name="text"/> is exactly one of the templates for these component names (used by <c>templated_only</c>).</summary>
    public static bool Matches(string text, IReadOnlyList<string> componentNames) =>
        text == Title || text == Investigating(componentNames) || text == Resolved(componentNames);

    private static string Join(IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count == 0 ? "the service" : string.Join(", ", list);
    }
}
