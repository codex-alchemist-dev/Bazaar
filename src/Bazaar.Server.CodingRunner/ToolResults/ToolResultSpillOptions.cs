namespace Bazaar.Server.CodingRunner.ToolResults;

/// <summary>
/// Numbers for the tool-result spill (doc 17, tool-result pipeline). Operator setting <c>Coding:Harness:ToolResults:InlineCapBytes</c>;
/// the preview sizes are <c>PreviewHeadBytes</c> and <c>PreviewTailBytes</c> under the same section. The values are starting points
/// for the benchmark to set, not fixed by the spec.
/// </summary>
public sealed record ToolResultSpillOptions
{
    /// <summary>The configuration section the options are read from.</summary>
    public const string Section = "Coding:Harness:ToolResults";

    /// <summary>A result over this many UTF-8 bytes is written to a spill file. 0 turns spilling off.</summary>
    public int InlineCapBytes { get; init; } = 32 * 1024;

    /// <summary>Bytes of the start of the result kept in the preview.</summary>
    public int PreviewHeadBytes { get; init; } = 4096;

    /// <summary>Bytes of the end of the result kept in the preview.</summary>
    public int PreviewTailBytes { get; init; } = 2048;

    /// <summary>Throws when a value cannot work. A preview must be smaller than the cap, or a spill would not shrink the result.</summary>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(InlineCapBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(PreviewHeadBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(PreviewTailBytes);
        if (InlineCapBytes > 0 && (long)PreviewHeadBytes + PreviewTailBytes >= InlineCapBytes)
            throw new ArgumentOutOfRangeException(nameof(InlineCapBytes), InlineCapBytes, "The cap must be larger than the head and tail previews together.");
    }

    /// <summary>Reads the options from configuration. An unset key keeps the default; a bad value throws at startup.</summary>
    public static ToolResultSpillOptions From(Microsoft.Extensions.Configuration.IConfiguration? configuration)
    {
        var d = new ToolResultSpillOptions();
        var options = new ToolResultSpillOptions
        {
            InlineCapBytes = Read(configuration, "InlineCapBytes", d.InlineCapBytes),
            PreviewHeadBytes = Read(configuration, "PreviewHeadBytes", d.PreviewHeadBytes),
            PreviewTailBytes = Read(configuration, "PreviewTailBytes", d.PreviewTailBytes),
        };
        options.Validate();
        return options;
    }

    private static int Read(Microsoft.Extensions.Configuration.IConfiguration? configuration, string name, int fallback)
    {
        var raw = configuration?[$"{Section}:{name}"];
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;
        return int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new InvalidOperationException($"{Section}:{name} must be a whole number (got '{raw}').");
    }
}
