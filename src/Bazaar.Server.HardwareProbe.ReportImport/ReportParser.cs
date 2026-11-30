using System.Globalization;
using System.Text.RegularExpressions;

namespace Bazaar.Server.HardwareProbe.ReportImport;

/// <summary>One GPU found in a report. Every field but the name is optional.</summary>
public sealed record ReportGpu(string Name, long? VramBytes, int? ShaderCount);

/// <summary>Which tool wrote the report, from its text.</summary>
public enum ReportFormat
{
    /// <summary>Not recognised.</summary>
    Unknown,

    /// <summary>A CPU-Z text report.</summary>
    CpuZ,

    /// <summary>A HWiNFO text report.</summary>
    HwInfo,
}

/// <summary>
/// Best-effort parser for CPU-Z and HWiNFO text reports (doc 74 section 5.4). It never throws: text it cannot read yields no GPUs, and
/// a block it half understands yields what it did understand. It reads text only and executes nothing. Name and count may appear in
/// either order inside a block. The recognised layouts are the ones in the fixtures; real reports vary by tool version.
/// </summary>
public static partial class ReportParser
{
    private static readonly string[] _shaderKeys = ["shaders", "stream processors", "cuda cores", "unified shaders", "shading units", "shader count"];
    private static readonly string[] _memoryKeys = ["memory size", "video memory", "memory", "vram"];

    /// <summary>The format of the report text.</summary>
    public static ReportFormat Detect(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Contains("CPU-Z", StringComparison.OrdinalIgnoreCase) ? ReportFormat.CpuZ
            : text.Contains("HWiNFO", StringComparison.OrdinalIgnoreCase) ? ReportFormat.HwInfo
            : ReportFormat.Unknown;
    }

    /// <summary>The GPUs in one report text.</summary>
    public static IReadOnlyList<ReportGpu> ParseGpus(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var gpus = new List<ReportGpu>();
        string? name = null;
        long? vram = null;
        int? shaders = null;
        var inBlock = false;

        void Flush()
        {
            if (inBlock && !string.IsNullOrWhiteSpace(name))
            {
                gpus.Add(new ReportGpu(name.Trim(), vram, shaders));
            }

            name = null;
            vram = null;
            shaders = null;
        }

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.All(c => c is '-' or '=' or '_'))
            {
                continue;
            }

            if (CpuZStart().IsMatch(line))
            {
                Flush();
                inBlock = true;
                continue;
            }

            if (HwInfoStart().Match(line) is { Success: true } hw)
            {
                Flush();
                inBlock = true;
                name = hw.Groups["n"].Value;
                continue;
            }

            // Any other section header ends the block, so CPU or disk "Name" lines are never read as a GPU.
            if (IsSectionHeader(line))
            {
                Flush();
                inBlock = false;
                continue;
            }

            if (!inBlock || !TrySplit(line, out var key, out var value))
            {
                continue;
            }

            var k = key.ToLowerInvariant();
            if (k == "name" && name is null)
            {
                name = value;
            }
            else if (_shaderKeys.Contains(k) && TryNumber(value, out var count) && count is > 0 and <= 100_000)
            {
                shaders = (int)count;
            }
            else if (_memoryKeys.Contains(k) && ParseSize(value) is { } bytes)
            {
                vram = bytes;
            }
        }

        Flush();
        return gpus;
    }

    /// <summary>A size such as <c>12 GB</c>, <c>12288 MBytes</c> or <c>12288 MB</c> in bytes. Null when it is not a size.</summary>
    public static long? ParseSize(string text)
    {
        var m = Size().Match(text ?? string.Empty);
        if (!m.Success || !double.TryParse(m.Groups["n"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || n < 0)
        {
            return null;
        }

        var unit = m.Groups["u"].Value.ToUpperInvariant();
        var scale = unit.StartsWith('G') ? 1024d * 1024 * 1024 : unit.StartsWith('M') ? 1024d * 1024 : 1024d;
        var bytes = n * scale;
        return bytes is > 0 and < 1e15 ? (long)bytes : null;
    }

    private static bool IsSectionHeader(string line) =>
        !line.Contains(':', StringComparison.Ordinal) && !TrySplit(line, out _, out _)
        || (line.StartsWith('[') && line.EndsWith(']'));

    private static bool TryNumber(string value, out long number)
    {
        var digits = new string([.. value.TakeWhile(c => char.IsAsciiDigit(c) || c == ',')]).Replace(",", string.Empty, StringComparison.Ordinal);
        return long.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out number);
    }

    // CPU-Z aligns with runs of spaces ("Name        NVIDIA ..."); HWiNFO uses "Key: Value".
    private static bool TrySplit(string line, out string key, out string value)
    {
        var colon = line.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0)
        {
            key = line[..colon].Trim();
            value = line[(colon + 1)..].Trim();
            return key.Length > 0 && value.Length > 0;
        }

        var m = Spaced().Match(line);
        key = m.Success ? m.Groups["k"].Value.Trim() : string.Empty;
        value = m.Success ? m.Groups["v"].Value.Trim() : string.Empty;
        return m.Success;
    }

    [GeneratedRegex(@"^Display adapter\s+\d+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CpuZStart();

    [GeneratedRegex(@"^\[GPU\s*#?\d*\s*:\s*(?<n>[^\]]+)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HwInfoStart();

    [GeneratedRegex(@"^(?<n>\d+(?:\.\d+)?)\s*(?<u>GBytes|GB|MBytes|MB|KBytes|KB)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Size();

    [GeneratedRegex(@"^(?<k>[A-Za-z][A-Za-z /()]*?)\s{2,}(?<v>\S.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Spaced();
}
