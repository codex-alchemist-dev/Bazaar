using System.Globalization;

namespace Bazaar.Soak;

/// <summary>The command line: <c>--name value</c> pairs after the command word.</summary>
public sealed class Options
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public Options(IEnumerable<string> args)
    {
        string? key = null;
        foreach (var a in args)
        {
            if (a.StartsWith("--", StringComparison.Ordinal))
            {
                key = a[2..];
                _values[key] = "true";
            }
            else if (key is not null)
            {
                _values[key] = a;
            }
        }
    }

    public string Get(string name, string fallback) => _values.TryGetValue(name, out var v) ? v : fallback;

    public string Require(string name) => _values.TryGetValue(name, out var v) ? v : throw new ArgumentException("Missing --" + name);

    public int GetInt(string name, int fallback) => _values.TryGetValue(name, out var v) ? int.Parse(v, CultureInfo.InvariantCulture) : fallback;

    public double GetDouble(string name, double fallback) => _values.TryGetValue(name, out var v) ? double.Parse(v, CultureInfo.InvariantCulture) : fallback;

    /// <summary>The ids the soak seeds and the host is configured for. Fixed, so a second run on the same install finds the same rows.</summary>
    public static Guid Agent(int i) => new($"50a40000-0000-4000-8000-0000000001{i:00}");

    public static Guid Gc(int i) => new($"50a40000-0000-4000-8000-0000000002{i:00}");

    public static readonly Guid BoardProjectId = new("50a40000-0000-4000-8000-0000000000a1");
    public static readonly Guid IntakeProjectId = new("50a40000-0000-4000-8000-0000000003a1");
    public static readonly Guid IntakeVaultId = new("50a40000-0000-4000-8000-0000000003a2");
}
