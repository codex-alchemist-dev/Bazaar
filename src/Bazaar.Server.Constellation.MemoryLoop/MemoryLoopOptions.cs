using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Constellation.MemoryLoop;

/// <summary>
/// Install options of the memory loop (docs/design/08-memory-system.md section 7.1), bound from <c>Bazaar:MemoryLoop</c>. They are options, not
/// settings-table rows (the settings-doc gate: no row for a key that is not registered). A bad value falls back to the default.
/// </summary>
public sealed record MemoryLoopOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:MemoryLoop";

    /// <summary>Default most episodes one consolidation run reads.</summary>
    public const int DefaultMaxEpisodes = 200;

    /// <summary>Default most notes the shift-start recall injects.</summary>
    public const int DefaultRecallMaxNotes = 8;

    /// <summary>Default most characters of excerpts the shift-start recall injects.</summary>
    public const int DefaultRecallMaxChars = 6000;

    /// <summary>True (the default) writes one episodic note when a turn ends. No model call.</summary>
    public bool EpisodesEnabled { get; init; } = true;

    /// <summary>True (the default) injects recent memory into the first turn after rest.</summary>
    public bool RecallEnabled { get; init; } = true;

    /// <summary>False (the default): the consolidation pass spends model tokens and needs a route the operator grants, so it is opt-in.</summary>
    public bool ConsolidationEnabled { get; init; }

    /// <summary>True when the dreaming pass is switched on (<c>Bazaar:MemoryLoop:Dreaming:Enabled</c>, off by default, doc 08 section 7.5). The pass itself lives in the memory-inbox module; here it only makes the worker run and the rest trigger queue the agent.</summary>
    public bool DreamingEnabled { get; init; }

    /// <summary>Most episodes one run reads, oldest first, so a backlog drains over several runs. At least 1.</summary>
    public int MaxEpisodes { get; init; } = DefaultMaxEpisodes;

    /// <summary>Wall-clock cap for one run, in minutes (<c>memory.consolidation.max_minutes</c>, 10).</summary>
    public int MaxMinutes { get; init; } = 10;

    /// <summary>Token cap for one run (<c>memory.consolidation.max_tokens</c>, 50000).</summary>
    public int MaxTokens { get; init; } = 50000;

    /// <summary>The gateway route the pass calls. The per-agent model whitelist must allow it.</summary>
    public string Route { get; init; } = "consolidation";

    /// <summary>Most notes the shift-start recall injects. At least 1.</summary>
    public int RecallMaxNotes { get; init; } = DefaultRecallMaxNotes;

    /// <summary>Most characters of excerpts the shift-start recall injects. At least 200.</summary>
    public int RecallMaxChars { get; init; } = DefaultRecallMaxChars;

    /// <summary>Reads the options from configuration.</summary>
    public static MemoryLoopOptions Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(SectionName);
        var consolidation = section.GetSection("Consolidation");
        var recall = section.GetSection("Recall");
        return new MemoryLoopOptions
        {
            EpisodesEnabled = !bool.TryParse(section["EpisodesEnabled"], out var episodes) || episodes,
            RecallEnabled = !bool.TryParse(recall["Enabled"], out var recallOn) || recallOn,
            ConsolidationEnabled = bool.TryParse(consolidation["Enabled"], out var on) && on,
            DreamingEnabled = bool.TryParse(section.GetSection("Dreaming")["Enabled"], out var dream) && dream,
            MaxEpisodes = Whole(consolidation["MaxEpisodes"], 1, DefaultMaxEpisodes),
            MaxMinutes = Whole(consolidation["MaxMinutes"], 1, 10),
            MaxTokens = Whole(consolidation["MaxTokens"], 1, 50000),
            Route = consolidation["Route"] is { Length: > 0 } route ? route : "consolidation",
            RecallMaxNotes = Whole(recall["MaxNotes"], 1, DefaultRecallMaxNotes),
            RecallMaxChars = Whole(recall["MaxChars"], 200, DefaultRecallMaxChars),
        };
    }

    private static int Whole(string? text, int minimum, int fallback) =>
        int.TryParse(text, out var value) && value >= minimum ? value : fallback;
}
