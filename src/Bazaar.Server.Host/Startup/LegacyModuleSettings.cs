using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Host.Startup;

/// <summary>
/// Maps the module enablement keys this install wrote before the Cdax rename (<c>Bazaar:Components:&lt;id&gt;:Enabled</c>) onto the
/// keys the shared kernel reads (<c>Cdax:Modules:&lt;id&gt;:Enabled</c>). A new key that is already set always wins. The kernel names
/// no product, so the host carries this step; the values read are the same as the old kernel read.
/// </summary>
internal static class LegacyModuleSettings
{
    private const string _legacyPrefix = "Bazaar:Components:";
    private const string _currentPrefix = "Cdax:Modules:";

    /// <summary>Module ids renamed after a release, mapped to the id they had.</summary>
    private static readonly IReadOnlyDictionary<string, string> _renamedIds =
        new Dictionary<string, string>(StringComparer.Ordinal) { ["ryusei"] = "ryusei-schedule" };

    public static void Apply(ConfigurationManager configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var ids = configuration.GetSection(_legacyPrefix.TrimEnd(':')).GetChildren().Select(c => c.Key)
            .Concat(_renamedIds.Keys)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        foreach (var id in ids)
        {
            if (configuration[_currentPrefix + id + ":Enabled"] is not null)
            {
                continue;
            }

            var value = configuration[_legacyPrefix + id + ":Enabled"];
            if (value is null && _renamedIds.TryGetValue(id, out var previous))
            {
                value = configuration[_currentPrefix + previous + ":Enabled"]
                    ?? configuration[_legacyPrefix + previous + ":Enabled"];
            }

            if (value is not null)
            {
                configuration[_currentPrefix + id + ":Enabled"] = value;
            }
        }
    }
}
