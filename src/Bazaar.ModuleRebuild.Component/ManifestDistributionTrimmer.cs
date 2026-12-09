using Bazaar.Distribution;
using Cdax.Core;
using Cdax.Core.Hosting;

namespace Bazaar.ModuleRebuild;

/// <summary>
/// Trims the server's shipped <c>distribution.json</c> to a module selection (BAZAAR-COMPONENTS section 3, owner-managed install set). An entry
/// whose component is not in the selection is dropped, so the new build does not load it: no manifest entry, no routes, no hosted services. A
/// kernel component is never dropped, and an entry that carries no component manifest is kept. When a kept component hard-depends on a dropped
/// one, nothing is built (the install set refuses such a selection already; this is the second check, at the file that decides what loads).
/// </summary>
/// <param name="distributionPath">The shipped manifest in the source tree (<c>Composition/distribution.json</c> of the server host).</param>
public sealed class ManifestDistributionTrimmer(string distributionPath) : IServerDistributionTrimmer
{
    /// <inheritdoc />
    public string Trim(IReadOnlyCollection<string> selectedModuleIds)
    {
        ArgumentNullException.ThrowIfNull(selectedModuleIds);
        var selected = selectedModuleIds.ToHashSet(StringComparer.Ordinal);
        var manifest = DistributionManifest.Parse(File.ReadAllText(distributionPath));
        var loaded = DistributionLoader.Load<ICdaxModule>(manifest);

        var dropped = new HashSet<DistributionEntry>();
        var keptIds = new HashSet<string>(StringComparer.Ordinal);
        var keptManifests = new List<ComponentManifest>();
        foreach (var group in loaded.GroupBy(l => l.Entry))
        {
            var keep = group.Any(l => l.Instance.Manifest.Kind == ComponentKind.Kernel || selected.Contains(l.Instance.Manifest.Id));
            if (!keep)
            {
                dropped.Add(group.Key);
                continue;
            }

            foreach (var l in group)
            {
                keptIds.Add(l.Instance.Manifest.Id);
                keptManifests.Add(l.Instance.Manifest);
            }
        }

        var broken = keptManifests
            .SelectMany(m => m.DependsOn.Where(d => !keptIds.Contains(d)).Select(d => m.Id + " needs " + d))
            .ToList();
        if (broken.Count > 0)
        {
            throw new InvalidOperationException("The trimmed distribution would leave a hard dependency out: " + string.Join(", ", broken));
        }

        return (manifest with { Entries = manifest.Entries.Where(e => !dropped.Contains(e)).ToList() }).ToJson();
    }
}
