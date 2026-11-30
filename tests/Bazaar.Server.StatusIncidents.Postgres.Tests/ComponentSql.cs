using System.Reflection;
using System.Text.RegularExpressions;
using Cdax.Database;

namespace Bazaar.Server.StatusIncidents.Postgres.Tests;

/// <summary>
/// Reads the base module's migrations from <c>Sql/components/{namespace}/NNNN_name.sql</c>, as the host's component source does (the
/// stock embedded source reads only the one-level <c>Sql/{namespace}/</c> layout). The provider ships no SQL of its own.
/// </summary>
internal sealed partial class ComponentSql(Assembly assembly) : IMigrationSource
{
    public IReadOnlyList<string> Namespaces() => [.. Files().Select(f => f.Namespace).Distinct(StringComparer.Ordinal)];

    public IReadOnlyList<MigrationFile> Load(string ns) => [.. Files().Where(f => f.Namespace == ns)];

    private IEnumerable<MigrationFile> Files()
    {
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            var match = ResourcePattern().Match(resource);
            if (!match.Success || !MigrationFile.TryParseFileName(match.Groups["file"].Value, out var version, out var name))
            {
                continue;
            }

            using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
            yield return new MigrationFile(match.Groups["namespace"].Value, version, name, reader.ReadToEnd());
        }
    }

    [GeneratedRegex(@"\.Sql\.components\.(?<namespace>[^.]+)\.(?<file>[^.]+\.sql)$")]
    private static partial Regex ResourcePattern();
}
