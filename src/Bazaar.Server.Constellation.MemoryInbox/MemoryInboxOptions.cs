using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Constellation.MemoryInbox;

/// <summary>
/// Install options of the inbox, the dreaming pass and erasure (docs/design/08-memory-system.md sections 7.4 to 7.6), bound from
/// <c>Bazaar:MemoryInbox</c> and <c>Bazaar:MemoryLoop:Dreaming</c>. Install options, not settings-table rows. A bad value falls back to the default.
/// </summary>
public sealed record MemoryInboxOptions
{
    /// <summary>Most pending items one agent may have.</summary>
    public int MaxPendingPerAgent { get; init; } = 50;

    /// <summary>Days after which a pending item becomes stale.</summary>
    public int ExpireDays { get; init; } = 30;

    /// <summary>Most notes one erase order may touch.</summary>
    public int MaxEraseNotes { get; init; } = 500;

    /// <summary>False (the default): the dreaming pass spends tokens and needs an operator-granted route.</summary>
    public bool DreamingEnabled { get; init; }

    /// <summary>The gateway route of the dreaming pass.</summary>
    public string DreamingRoute { get; init; } = "dreaming";

    /// <summary>Wall-clock cap of one run, minutes.</summary>
    public int DreamingMaxMinutes { get; init; } = 10;

    /// <summary>Token cap of one run.</summary>
    public int DreamingMaxTokens { get; init; } = 50000;

    /// <summary>Most notes one run reads.</summary>
    public int DreamingMaxNotes { get; init; } = 60;

    /// <summary>Most proposals one run keeps.</summary>
    public int DreamingMaxItems { get; init; } = 10;

    /// <summary>Least hours between two runs for one agent.</summary>
    public int DreamingMinHours { get; init; } = 24;

    /// <summary>Reads the options.</summary>
    public static MemoryInboxOptions Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var inbox = configuration.GetSection("Bazaar:MemoryInbox");
        var dream = configuration.GetSection("Bazaar:MemoryLoop:Dreaming");
        return new MemoryInboxOptions
        {
            MaxPendingPerAgent = Whole(inbox["MaxPendingPerAgent"], 1, 50),
            ExpireDays = Whole(inbox["ExpireDays"], 1, 30),
            MaxEraseNotes = Whole(inbox["MaxEraseNotes"], 1, 500),
            DreamingEnabled = bool.TryParse(dream["Enabled"], out var on) && on,
            DreamingRoute = dream["Route"] is { Length: > 0 } route ? route : "dreaming",
            DreamingMaxMinutes = Whole(dream["MaxMinutes"], 1, 10),
            DreamingMaxTokens = Whole(dream["MaxTokens"], 1, 50000),
            DreamingMaxNotes = Whole(dream["MaxNotes"], 1, 60),
            DreamingMaxItems = Whole(dream["MaxItems"], 1, 10),
            DreamingMinHours = Whole(dream["MinHours"], 0, 24),
        };
    }

    private static int Whole(string? text, int minimum, int fallback) =>
        int.TryParse(text, out var value) && value >= minimum ? value : fallback;
}
