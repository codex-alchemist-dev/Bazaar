using System.Globalization;

namespace Bazaar.Client.Dashboard;

/// <summary>A piece of a sentence; a machine value (a token count, a cost) shows in mono (doc 101 section 1.1).</summary>
/// <param name="Text">The words or the figure.</param>
/// <param name="IsMachineValue">True for a machine value.</param>
public sealed record TextPiece(string Text, bool IsMachineValue = false);

/// <summary>One sentence of a dashboard section, made of pieces so machine values can be set in mono.</summary>
public sealed record Phrase(IReadOnlyList<TextPiece> Pieces)
{
    /// <summary>The sentence as plain text.</summary>
    public string Text => string.Concat(Pieces.Select(p => p.Text));

    /// <summary>A sentence of plain words.</summary>
    public static Phrase Of(string text) => new([new TextPiece(text)]);
}

/// <summary>The state the build-health section shows as a word plus colour.</summary>
public enum HealthState
{
    /// <summary>Builds ran and no project has an alert.</summary>
    Healthy,

    /// <summary>At least one project has an alert.</summary>
    Warning,

    /// <summary>No builds ran in the health window.</summary>
    NoData,
}

/// <summary>
/// One calm section below the queue: a heading with small figures beside it (<see cref="Figures"/>, such as "2 ready"), then the
/// sentences that name people (<see cref="Lines"/>), then the sentences built from counts (<see cref="Sentences"/>). Build health also
/// has a <see cref="Health"/> state and its word. A section the dashboard does not know keeps its figures as <see cref="Rows"/>.
/// </summary>
public sealed record DigestSection(
    string Title,
    IReadOnlyList<string> Figures,
    IReadOnlyList<ActorLine> Lines,
    IReadOnlyList<Phrase> Sentences,
    HealthState? Health = null,
    string? HealthWord = null,
    IReadOnlyList<DashboardItem>? Rows = null);

/// <summary>
/// What the dashboard shows, built from its model (doc 101 section 1.1, "Sentences over metrics"; doc 28 start screen): the decision
/// queue first, then "While you were away", "Agents and board", "Build health" and "Usage", then any section the client does not
/// know, as its figures. The server sends counts (doc 02 "since last seen"); this turns the counts it knows into sentences and leaves
/// the rest as they came. Pure: no toolkit types and no clock of its own.
/// </summary>
/// <param name="Queue">The items waiting on the person, in the order to act on them.</param>
/// <param name="QueueCount">How many things wait: the sum of the rows' counts.</param>
/// <param name="Sections">The calm sections, in order.</param>
public sealed record DashboardDigest(IReadOnlyList<WaitingItem> Queue, int QueueCount, IReadOnlyList<DigestSection> Sections)
{
    /// <summary>The server's section titles (Bazaar.Server.Dashboard.* sources).</summary>
    public const string AwaitingYouTitle = "Awaiting you";

    public const string UnreadTitle = "Unread and mentions";

    public const string AgentsKanbanTitle = "Agents and Kanban";

    public const string WorkLoopTitle = "Work loop";

    public const string BuildHealthTitle = "Build health";

    public const string UsageTodayTitle = "Usage today";

    /// <summary>The titles the dashboard shows its calm sections under.</summary>
    public const string AwayHeading = "While you were away";

    public const string AgentsHeading = "Agents and board";

    public const string HealthHeading = "Build health";

    public const string UsageHeading = "Usage";

    private const string _sinceLastHere = " since you were last here.";

    private static readonly HashSet<string> _known = new(StringComparer.Ordinal)
    {
        AwaitingYouTitle, UnreadTitle, AgentsKanbanTitle, WorkLoopTitle, BuildHealthTitle, UsageTodayTitle,
    };

    /// <summary>True when there is nothing to show at all.</summary>
    public bool IsEmpty => Queue.Count == 0 && Sections.Count == 0;

    /// <summary>Builds the digest of <paramref name="dashboard"/>.</summary>
    /// <param name="dashboard">The dashboard model.</param>
    /// <param name="now">The time "since" sentences are relative to.</param>
    /// <param name="relative">Turns a time into words relative to now, such as "3 min" or "yesterday".</param>
    public static DashboardDigest From(DashboardPaneViewModel dashboard, DateTimeOffset now, Func<DateTimeOffset, DateTimeOffset, string> relative)
    {
        ArgumentNullException.ThrowIfNull(dashboard);
        ArgumentNullException.ThrowIfNull(relative);
        var sections = dashboard.Sections;
        // A list from the model leads; a count of a kind the list does not hold still shows, so nothing the server counts is lost.
        var derived = Derived(sections);
        var listed = dashboard.Waiting;
        var queue = WaitingItem.Order(listed is null ? derived : listed.Concat(derived.Where(d => listed.All(item => item.Kind != d.Kind))));
        var calm = new List<DigestSection>();
        Add(calm, AwaySection(Find(sections, UnreadTitle), dashboard.Away));
        Add(calm, AgentsSection(Find(sections, AgentsKanbanTitle), Find(sections, WorkLoopTitle), dashboard.Agents, now, relative));
        Add(calm, HealthSection(Find(sections, BuildHealthTitle)));
        Add(calm, UsageSection(Find(sections, UsageTodayTitle)));
        foreach (var other in sections.Where(s => !_known.Contains(s.Title)))
        {
            calm.Add(new DigestSection(other.Title, [], [], [], Rows: other.Items));
        }

        return new DashboardDigest(queue, queue.Sum(item => item.Count), calm);
    }

    // Without a "waiting" list the queue is the nonzero counts of "Awaiting you", plus unread mentions.
    private static List<WaitingItem> Derived(IReadOnlyList<DashboardSection> sections)
    {
        var items = new List<WaitingItem>();
        if (Find(sections, AwaitingYouTitle) is { } awaiting)
        {
            foreach (var item in awaiting.Items)
            {
                if (item.Count is not ({ } n and > 0)) continue;
                var kind = item.Label switch
                {
                    "Approvals pending" => WaitingKind.Approval,
                    "Account requests" => WaitingKind.Account,
                    "Cards in Review" => WaitingKind.Card,
                    "Agents in the Psych Ward" => WaitingKind.Ward,
                    _ => WaitingKind.Other,
                };
                items.Add(new WaitingItem(kind, item.Label, Count: n, IsCount: true));
            }
        }

        if (Count(Find(sections, UnreadTitle), "Unread mentions") is { } mentions and > 0)
        {
            items.Add(new WaitingItem(WaitingKind.Mention, "Unread mentions", Count: mentions, IsCount: true));
        }

        return items;
    }

    private static DigestSection? AwaySection(DashboardSection? unread, IReadOnlyList<ActorLine>? lines)
    {
        if (unread is null && lines is not { Count: > 0 }) return null;
        var sentences = new List<Phrase>();
        var figures = new List<string>();
        var chats = Count(unread, "Unread GCs");
        var messages = Count(unread, "Unread messages");
        if (chats is not null || messages is not null)
        {
            // Caught up only when every count the server sent is zero; with one count missing the other speaks alone.
            sentences.Add(Phrase.Of((messages, chats) switch
            {
                ({ } m, { } c) when m > 0 && c > 0 => Plural(m, "unread message", "unread messages") + " in " + Plural(c, "chat", "chats") + ".",
                ({ } m, _) when m > 0 => Plural(m, "unread message", "unread messages") + ".",
                (_, { } c) when c > 0 => Plural(c, "chat has", "chats have") + " unread messages.",
                _ => "You are caught up on every chat.",
            }));
            if (messages is { } count and > 0) figures.Add(Number(count) + " unread");
        }

        return new DigestSection(AwayHeading, figures, lines ?? [], sentences);
    }

    private static DigestSection? AgentsSection(
        DashboardSection? board,
        DashboardSection? loop,
        IReadOnlyList<ActorLine>? lines,
        DateTimeOffset now,
        Func<DateTimeOffset, DateTimeOffset, string> relative)
    {
        if (board is null && loop is null && lines is not { Count: > 0 }) return null;
        var figures = new List<string>();
        var sentences = new List<Phrase>();
        AddFigure(figures, Count(board, "Ready"), "ready");
        AddFigure(figures, Count(board, "In progress"), "in progress");
        AddFigure(figures, Count(board, "Review"), "in review");

        var onShift = Count(board, "Agents on shift") ?? Count(loop, "On shift");
        var resting = Count(board, "Agents resting");
        if (onShift is not null || resting is not null)
        {
            var a = onShift ?? 0;
            var r = resting ?? 0;
            sentences.Add(Phrase.Of((a, r) switch
            {
                (0, 0) => "No agent is on shift.",
                (0, _) => "No agent is on shift; " + Number(r) + " " + Be(r) + " resting.",
                (_, 0) => Plural(a, "agent", "agents") + " " + Be(a) + " on shift.",
                _ => Plural(a, "agent", "agents") + " " + Be(a) + " on shift and " + Number(r) + " " + Be(r) + " resting.",
            }));
        }

        // The work loop's people, in one sentence: "1 is wrapping up, 1 is on vacation and 1 was called in."
        var states = new List<string>();
        AddState(states, Count(loop, "Wrapping up"), "wrapping up");
        AddState(states, Count(loop, "On break"), "on a break");
        AddState(states, Count(loop, "On vacation"), "on vacation");
        AddState(states, Count(loop, "Off shift"), "off shift");
        if (Count(loop, "Called in") is { } called and > 0) states.Add(Number(called) + (called == 1 ? " was" : " were") + " called in");
        if (states.Count > 0)
        {
            // The first part names the agents so the sentence stands alone: "1 agent is wrapping up and 1 is on vacation."
            var first = states[0];
            var space = first.IndexOf(' ', StringComparison.Ordinal);
            states[0] = first[..space] + (first[..space] == "1" ? " agent" : " agents") + first[space..];
            sentences.Add(Phrase.Of(Join(states) + "."));
        }

        if (Count(board, "Done since last seen") is { } done and > 0)
        {
            sentences.Add(Phrase.Of(Plural(done, "card", "cards") + (done == 1 ? " was" : " were") + " finished" + _sinceLastHere));
        }

        if (Count(board, "Loop-guard trips since last seen") is { } trips and > 0)
        {
            sentences.Add(Phrase.Of("The loop guard tripped " + (trips == 1 ? "once" : Number(trips) + " times") + _sinceLastHere));
        }

        if (Count(loop, "Stalled cards being revived") is { } stalled and > 0)
        {
            sentences.Add(Phrase.Of(Plural(stalled, "stalled card", "stalled cards") + " " + Be(stalled) + " being revived."));
        }

        if (Count(loop, "Handed back to Ready since last seen") is { } back and > 0)
        {
            sentences.Add(Phrase.Of(Plural(back, "card", "cards") + " went back to Ready" + _sinceLastHere));
        }

        if (Count(loop, "Resume wakes since last seen") is { } wakes and > 0)
        {
            sentences.Add(Phrase.Of(Plural(wakes, "agent was", "agents were") + " woken to resume work" + _sinceLastHere));
        }

        if (Count(loop, "Planning rounds since last seen") is { } rounds and > 0)
        {
            sentences.Add(Phrase.Of(Plural(rounds, "planning round", "planning rounds") + " ran" + _sinceLastHere));
        }

        if (Count(loop, "Handover notes since last seen") is { } notes and > 0)
        {
            sentences.Add(Phrase.Of(Plural(notes, "handover note was", "handover notes were") + " written" + _sinceLastHere));
        }

        AddLast(sentences, Value(loop, "Last planning round"), "The last planning round was ", "No planning round has run yet.", now, relative);
        AddLast(sentences, Value(loop, "Last handover note"), "The last handover note was written ", "No handover note has been written yet.", now, relative);

        return new DigestSection(AgentsHeading, figures, lines ?? [], sentences);
    }

    private static DigestSection? HealthSection(DashboardSection? health)
    {
        if (health is null) return null;
        var projects = Count(health, "Projects tracked") ?? 0;
        var alerts = Count(health, "Projects with alerts") ?? 0;
        var builds = Count(health, "Builds in window") ?? 0;
        var rate = Value(health, "Build pass rate");
        var (state, word) = alerts > 0 ? (HealthState.Warning, "Warning") : builds == 0 ? (HealthState.NoData, "No builds") : (HealthState.Healthy, "Healthy");
        var ran = builds == 0
            ? "no builds ran in the health window"
            : rate is { Length: > 0 } && rate.EndsWith('%')
                ? rate + " of " + Plural(builds, "build", "builds") + " passed in the health window"
                : Plural(builds, "build", "builds") + " ran in the health window";
        var sentence = alerts > 0
            ? Number(alerts) + " of " + Plural(projects, "project", "projects") + " " + (alerts == 1 ? "has" : "have") + " alerts, and " + Short(ran) + "."
            : projects == 0 && builds == 0
                ? "No projects are tracked yet."
                : Capitalise(ran) + " across " + Plural(projects, "project", "projects") + ".";
        return new DigestSection(HealthHeading, [], [], [Phrase.Of(sentence)], state, word);
    }

    private static DigestSection? UsageSection(DashboardSection? usage)
    {
        if (usage is null) return null;
        var calls = Long(usage, "Calls today");
        var tokens = Long(usage, "Tokens today");
        var cost = Value(usage, "Estimated cost today");
        var sentences = new List<Phrase>();
        if (calls is not null || tokens is not null)
        {
            if ((calls ?? 0) == 0 && (tokens ?? 0) == 0)
            {
                sentences.Add(Phrase.Of("No model calls yet today."));
            }
            else
            {
                var pieces = new List<TextPiece>();
                if (calls is { } c)
                {
                    pieces.Add(new TextPiece(Number(c), true));
                    pieces.Add(new TextPiece(c == 1 ? " call" : " calls"));
                }

                if (tokens is { } t)
                {
                    pieces.Add(new TextPiece(calls is null ? string.Empty : " and "));
                    pieces.Add(new TextPiece(Number(t), true));
                    pieces.Add(new TextPiece(t == 1 ? " token" : " tokens"));
                }

                pieces.Add(new TextPiece(" so far today"));
                pieces.AddRange(CostPieces(cost));
                pieces.Add(new TextPiece("."));
                sentences.Add(new Phrase(pieces));
            }
        }

        if (Count(usage, "Lanes near limit") is { } lanes)
        {
            sentences.Add(Phrase.Of(lanes switch
            {
                0 => "No lane is near its limit.",
                1 => "1 lane is near its limit.",
                _ => Number(lanes) + " lanes are near their limit.",
            }));
        }

        return sentences.Count == 0 ? null : new DigestSection(UsageHeading, [], [], sentences);
    }

    // "$3.18 est." reads "an estimated $3.18"; "(partial)" means some calls have no price, so the figure is a floor.
    private static IEnumerable<TextPiece> CostPieces(string? cost)
    {
        if (cost is null) yield break;
        if (cost == "unknown")
        {
            yield return new TextPiece(", at a cost not yet known");
            yield break;
        }

        var partial = cost.Contains("(partial)", StringComparison.Ordinal);
        var figure = cost.Replace("(partial)", string.Empty, StringComparison.Ordinal).Replace("est.", string.Empty, StringComparison.Ordinal).Trim();
        if (figure.Length == 0) yield break;
        yield return new TextPiece(partial ? ", at least " : ", an estimated ");
        yield return new TextPiece(figure, true);
    }

    // A relative time as the end of "... was {x}.": "3 min ago", "just now", "yesterday", "on Tuesday", "on 12 Dec".
    private static string Ago(string relative) => relative switch
    {
        "now" => "just now",
        "today" or "yesterday" or "tomorrow" => relative,
        _ when relative.Length > 0 && char.IsAsciiDigit(relative[0]) && (relative.EndsWith(" min", StringComparison.Ordinal) || relative.EndsWith(" h", StringComparison.Ordinal)) => relative + " ago",
        _ => "on " + relative,
    };

    // A "last" figure: a UTC time as words ("... was yesterday."), or "never" as its own sentence. Anything else is left out.
    private static void AddLast(List<Phrase> sentences, string? value, string lead, string never, DateTimeOffset now, Func<DateTimeOffset, DateTimeOffset, string> relative)
    {
        if (value is null) return;
        if (string.Equals(value, "never", StringComparison.OrdinalIgnoreCase))
        {
            sentences.Add(Phrase.Of(never));
        }
        else if (DateTimeOffset.TryParseExact(value, "yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
        {
            sentences.Add(Phrase.Of(lead + Ago(relative(at, now)) + "."));
        }
    }

    private static void Add(List<DigestSection> sections, DigestSection? section)
    {
        if (section is not null) sections.Add(section);
    }

    private static void AddFigure(List<string> figures, int? count, string word)
    {
        if (count is { } n) figures.Add(Number(n) + " " + word);
    }

    private static void AddState(List<string> states, int? count, string words)
    {
        if (count is { } n and > 0) states.Add(Number(n) + " " + Be(n) + " " + words);
    }

    private static string Join(List<string> parts) => parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];

    // After the alerts the window is understood: "and 92% of 48 builds passed."
    private static string Short(string ran) => ran.Replace(" in the health window", string.Empty, StringComparison.Ordinal);

    private static string Capitalise(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static string Be(long n) => n == 1 ? "is" : "are";

    private static string Plural(long n, string one, string many) => Number(n) + " " + (n == 1 ? one : many);

    private static string Number(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    private static DashboardSection? Find(IReadOnlyList<DashboardSection> sections, string title) => sections.FirstOrDefault(s => s.Title == title);

    private static string? Value(DashboardSection? section, string label) => section?.Items.FirstOrDefault(i => i.Label == label)?.Value;

    private static int? Count(DashboardSection? section, string label) => section?.Items.FirstOrDefault(i => i.Label == label)?.Count;

    private static long? Long(DashboardSection? section, string label) =>
        Value(section, label) is { } text && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
}
