using System.Text.RegularExpressions;

namespace Bazaar.Server.HardwareProbe;

/// <summary>
/// Vendor and discrete-versus-integrated rules shared by the provider modules (doc 74 section 5.2, kept from Resibo): an Intel Arc
/// adapter is discrete, a bare "Intel(R) Graphics" is integrated (Arrow Lake integrated GPUs report that generic name). Pure text
/// logic with no dependency, so it lives with the contracts and every provider uses the same answer.
/// </summary>
public static partial class GpuClassifier
{
    /// <summary>The vendor name for a PCI vendor id (hex, with or without <c>0x</c>), or <c>unknown</c>.</summary>
    public static string VendorName(string pciVendorId) => Normalise(pciVendorId) switch
    {
        "10de" => "nvidia",
        "1002" or "1022" => "amd",
        "8086" => "intel",
        "1414" => "microsoft",
        "5143" => "qualcomm",
        _ => "unknown",
    };

    /// <summary>Lower-case hex of a PCI id without the <c>0x</c> prefix, padded to four digits.</summary>
    public static string Normalise(string pciId)
    {
        ArgumentNullException.ThrowIfNull(pciId);
        var t = pciId.Trim().ToLowerInvariant();
        if (t.StartsWith("0x", StringComparison.Ordinal))
        {
            t = t[2..];
        }

        return t.Length < 4 ? t.PadLeft(4, '0') : t;
    }

    /// <summary>True for a discrete GPU. An unknown vendor is not assumed discrete.</summary>
    public static bool IsDiscrete(string vendor, string adapterName)
    {
        ArgumentNullException.ThrowIfNull(vendor);
        ArgumentNullException.ThrowIfNull(adapterName);
        var v = vendor.ToLowerInvariant();
        if (v.Contains("nvidia", StringComparison.Ordinal))
        {
            return true;
        }

        if (v.Contains("intel", StringComparison.Ordinal))
        {
            return IntelDiscrete().IsMatch(adapterName);
        }

        if (v.Contains("amd", StringComparison.Ordinal) || v.Contains("ati", StringComparison.Ordinal) || v.Contains("advanced micro", StringComparison.Ordinal))
        {
            return !AmdIntegrated().IsMatch(adapterName);
        }

        return false;
    }

    [GeneratedRegex(@"\b(arc|iris(\(r\))?\s+xe\s+max|data\s+center\s+gpu)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IntelDiscrete();

    [GeneratedRegex(@"radeon(\(tm\))?\s+graphics|\bvega\s+\d+\b|ryzen", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AmdIntegrated();
}
