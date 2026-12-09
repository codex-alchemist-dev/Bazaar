namespace Bazaar.Release.Sbom.Osv;

/// <summary>CVSS v3 base score from a vector string (FIRST specification, versions 3.0 and 3.1). Returns null for anything it cannot read.</summary>
internal static class Cvss
{
    internal static double? BaseScore(string? vector)
    {
        if (string.IsNullOrEmpty(vector) || !vector.StartsWith("CVSS:3.", StringComparison.Ordinal))
        {
            return null;
        }

        var m = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in vector.Split('/').Skip(1))
        {
            var kv = part.Split(':');
            if (kv.Length == 2)
            {
                m[kv[0]] = kv[1];
            }
        }

        if (!m.TryGetValue("AV", out var av) || !m.TryGetValue("AC", out var ac) || !m.TryGetValue("PR", out var pr)
            || !m.TryGetValue("UI", out var ui) || !m.TryGetValue("S", out var scope)
            || !m.TryGetValue("C", out var c) || !m.TryGetValue("I", out var i) || !m.TryGetValue("A", out var a))
        {
            return null;
        }

        var changed = scope == "C";
        double? avW = av switch { "N" => 0.85, "A" => 0.62, "L" => 0.55, "P" => 0.2, _ => null };
        double? acW = ac switch { "L" => 0.77, "H" => 0.44, _ => null };
        double? prW = pr switch { "N" => 0.85, "L" => changed ? 0.68 : 0.62, "H" => changed ? 0.5 : 0.27, _ => null };
        double? uiW = ui switch { "N" => 0.85, "R" => 0.62, _ => null };
        double? cW = Impact(c), iW = Impact(i), aW = Impact(a);
        if (avW is null || acW is null || prW is null || uiW is null || cW is null || iW is null || aW is null || scope is not ("U" or "C"))
        {
            return null;
        }

        var iss = 1 - ((1 - cW.Value) * (1 - iW.Value) * (1 - aW.Value));
        var impact = changed ? (7.52 * (iss - 0.029)) - (3.25 * Math.Pow(iss - 0.02, 15)) : 6.42 * iss;
        if (impact <= 0)
        {
            return 0;
        }

        var exploit = 8.22 * avW.Value * acW.Value * prW.Value * uiW.Value;
        return RoundUp(Math.Min(changed ? 1.08 * (impact + exploit) : impact + exploit, 10));
    }

    internal static AdvisorySeverity Rate(double score) => score switch
    {
        >= 9.0 => AdvisorySeverity.Critical,
        >= 7.0 => AdvisorySeverity.High,
        >= 4.0 => AdvisorySeverity.Medium,
        > 0 => AdvisorySeverity.Low,
        _ => AdvisorySeverity.Unknown,
    };

    private static double? Impact(string v) => v switch { "H" => 0.56, "L" => 0.22, "N" => 0, _ => null };

    private static double RoundUp(double x)
    {
        var i = (int)Math.Round(x * 100000);
        return i % 10000 == 0 ? i / 100000.0 : (Math.Floor(i / 10000.0) + 1) / 10.0;
    }
}
