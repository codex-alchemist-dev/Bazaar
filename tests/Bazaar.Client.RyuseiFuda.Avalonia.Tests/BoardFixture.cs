using System.Text.Json;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.RyuseiFuda.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.RyuseiFuda.Avalonia.Tests;

/// <summary>A board snapshot as a pane model, with a fixed clock so card ages are the same on every run.</summary>
internal static class BoardFixture
{
    public static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    public const string Charles = "0196a6f0-0000-7000-8000-0000000000c1";
    public const string Mira = "0196a6f0-0000-7000-8000-0000000000c2";
    public const string Juno = "0196a6f0-0000-7000-8000-0000000000c3";

    public static KanbanPaneViewModel Pane(string modelJson) =>
        new(new PaneDescriptor(PaneKinds.Kanban, "RyuseiFuda · Board", string.Empty, JsonElement.Parse(modelJson)), clock: new FixedClock(Now));

    /// <summary>One card as JSON. <paramref name="owner"/> is (id, name, hue) or null for an unowned card.</summary>
    public static string Card(
        int n,
        string title,
        string state,
        (string Id, string Name, int Hue)? owner = null,
        TimeSpan? age = null,
        int attachments = 0,
        (int Number, string State)? pr = null,
        string? blockedBy = null,
        string? triggers = null)
    {
        var fields = new List<string>
        {
            $"\"id\":\"{Id(n)}\"",
            $"\"title\":{JsonSerializer.Serialize(title)}",
            $"\"state\":\"{state}\"",
        };
        if (owner is { } o)
        {
            fields.Add($"\"ownerAgentId\":\"{o.Id}\"");
            fields.Add($"\"ownerName\":{JsonSerializer.Serialize(o.Name)}");
            fields.Add($"\"ownerHue\":{o.Hue}");
        }

        if (age is { } a) fields.Add($"\"createdAt\":\"{(Now - a):O}\"");
        if (attachments > 0) fields.Add($"\"attachmentCount\":{attachments}");
        if (pr is { } p) fields.Add($"\"pullRequest\":{{\"number\":{p.Number},\"state\":\"{p.State}\"}}");
        if (blockedBy is not null)
        {
            fields.Add($"\"unfinishedBlockerIds\":[\"{Id(900 + n)}\"]");
            fields.Add($"\"blockerTitles\":[{JsonSerializer.Serialize(blockedBy)}]");
        }

        if (triggers is not null) fields.Add($"\"triggers\":{triggers}");
        return "{" + string.Join(",", fields) + "}";
    }

    public static string Cards(params string[] cards) => "{\"cards\":[" + string.Join(",", cards) + "]}";

    public static Guid Id(int n) => Guid.Parse($"0196a6f0-0000-7000-8000-{n:D12}");

    /// <summary>
    /// A realistic board for the frames: 14 cards over the five lanes, three owners and some unowned cards, one blocked card, cards with
    /// attachments and pull requests, and a trigger chip.
    /// </summary>
    public static string Realistic()
    {
        var charles = (Charles, "Charles", 0);
        var mira = (Mira, "Mira Okafor", 6);
        var juno = (Juno, "Juno", 9);
        return Cards(
            Card(1, "Draft the onboarding tour copy", "backlog", age: TimeSpan.FromDays(6)),
            Card(2, "Spike Valkey presence on Linux hosts", "backlog", age: TimeSpan.FromDays(12)),
            Card(3, "Profile cards show the member's timezone", "backlog", mira, TimeSpan.FromDays(2)),
            Card(4, "Archive export as a single zip", "backlog", age: TimeSpan.FromDays(9)),
            Card(5, "Lane keys in the which-key sheet", "ready", juno, TimeSpan.FromDays(1)),
            Card(6, "Theme file hot reload while the app runs", "ready", charles, TimeSpan.FromDays(3), attachments: 2),
            Card(7, "Wire the board to the region map", "in_progress", charles, TimeSpan.FromHours(5), pr: (2841, "draft")),
            Card(8, "Paper theme contrast pass", "in_progress", mira, TimeSpan.FromDays(1), attachments: 3, pr: (2838, "open")),
            Card(
                9, "Move the vault index to pg_search", "in_progress", juno, TimeSpan.FromDays(4), blockedBy: "Postgres 18 image",
                triggers: """[{"id":"t1","kind":"timer","state":"active","nextFire":"2026-12-14T09:00:00Z","purpose":"Check the image build"}]"""),
            Card(10, "Status bar connection label", "review", charles, TimeSpan.FromHours(2), pr: (2830, "open")),
            Card(11, "Dashboard decision queue as sentences", "review", mira, TimeSpan.FromHours(20), pr: (2827, "open")),
            Card(12, "Line icon catalogue", "done", juno, TimeSpan.FromDays(3), pr: (2790, "merged")),
            Card(13, "Shared building blocks v2", "done", charles, TimeSpan.FromDays(2), pr: (2801, "merged")),
            Card(14, "Fonts bundled in every head", "done", age: TimeSpan.FromDays(6)));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
