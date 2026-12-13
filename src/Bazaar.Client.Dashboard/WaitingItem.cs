using System.Globalization;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Dashboard;

/// <summary>What kind of thing waits on the person in the dashboard's decision queue (doc 101 section 1.1, "Sentences over metrics").</summary>
public enum WaitingKind
{
    /// <summary>An approval: an outward high-impact action or a merge that needs the owner's yes or no.</summary>
    Approval,

    /// <summary>A decision the Council escalated to the owner.</summary>
    Decision,

    /// <summary>An account a person has to create for an agent, because the platform does not let agents sign up.</summary>
    Account,

    /// <summary>A pull request to review.</summary>
    Review,

    /// <summary>A board card waiting in the Review column.</summary>
    Card,

    /// <summary>An agent in the Psych Ward.</summary>
    Ward,

    /// <summary>An @mention of the person.</summary>
    Mention,

    /// <summary>Anything else the server names; its sentence comes from the model's own text.</summary>
    Other,
}

/// <summary>
/// One row of the decision queue. Either an item with an actor ("Charles asks you to approve the staging deploy"), from the model's
/// optional <c>waiting</c> list, or a count with no actor ("2 approvals are waiting for your answer"), built from the counts of the
/// server's "Awaiting you" section when the model has no list. <see cref="Sentence"/> is the row's whole sentence and
/// <see cref="Predicate"/> the part after the actor, so a view can colour the actor's name.
/// </summary>
/// <param name="Kind">What waits.</param>
/// <param name="Subject">What it is about, such as "the staging deploy"; the label for a count of an unknown kind.</param>
/// <param name="Actor">Who asks, or null for a count.</param>
/// <param name="Hue">The actor's index in the hue family (their Constellation star's hue).</param>
/// <param name="IsAgent">True when the actor is an agent.</param>
/// <param name="At">When it started waiting, or null when not known.</param>
/// <param name="Count">How many it stands for: 1 for an item with an actor.</param>
/// <param name="Urgent">True when the server marks it urgent; it then leads the queue.</param>
/// <param name="Text">The model's own predicate, which replaces the built one when set.</param>
/// <param name="KeysOverride">The model's own key sequence, which replaces the kind's default.</param>
/// <param name="PaneOverride">The model's own pane kind, which replaces the kind's default.</param>
/// <param name="IsCount">True for a row built from a count (no list item behind it).</param>
public sealed record WaitingItem(
    WaitingKind Kind,
    string Subject,
    string? Actor = null,
    int Hue = 0,
    bool IsAgent = false,
    DateTimeOffset? At = null,
    int Count = 1,
    bool Urgent = false,
    string? Text = null,
    string? KeysOverride = null,
    string? PaneOverride = null,
    bool IsCount = false)
{
    /// <summary>
    /// The mnemonic of the existing command that opens where this item lives, shown as the row's key: <c>pulls</c> for a review,
    /// <c>kanban</c> for a card, <c>council</c> for a decision, <c>unread</c> for a mention (it opens the first chat with unread
    /// messages, doc 100 section 3.5). <c>Enter</c> on the row runs this key through the head's key layer (<see cref="DashboardDrill"/>).
    /// Null when no command opens it (approvals, account requests and ward stays have none yet).
    /// </summary>
    public string? Keys => KeysOverride ?? Kind switch
    {
        WaitingKind.Review => "pulls",
        WaitingKind.Card => "kanban",
        WaitingKind.Decision => "council",
        WaitingKind.Mention => "unread",
        _ => null,
    };

    /// <summary>
    /// The pane that opening the row brings into view when it has no key, or null when it has none: approvals open the Approvals pane
    /// (doc 100 section 4, "each drilling into its pane or chat"). Account requests and ward stays have no pane in any client yet.
    /// </summary>
    public string? PaneKind => PaneOverride ?? Kind switch
    {
        WaitingKind.Review => PaneKinds.PullRequests,
        WaitingKind.Card => PaneKinds.Kanban,
        WaitingKind.Decision => PaneKinds.Council,
        WaitingKind.Approval => PaneKinds.Approvals,
        _ => null,
    };

    /// <summary>
    /// The status-bar notice when nothing in this client opens the row (doc 100 section 3.5: a missing handler shows a notice, it does
    /// not fail in the log), such as "No pane in this client shows approvals".
    /// </summary>
    public string NothingOpensNotice => "No pane in this client shows " + Kind switch
    {
        WaitingKind.Approval => "approvals",
        WaitingKind.Decision => "Council decisions",
        WaitingKind.Account => "account requests",
        WaitingKind.Review => "pull requests",
        WaitingKind.Card => "the board",
        WaitingKind.Ward => "the Psych Ward",
        WaitingKind.Mention => "your unread chats",
        _ => "this item",
    };

    /// <summary>How soon it needs the person: 0 blocks someone's work (approvals, decisions, accounts), 1 waits on a review, 2 is to read.</summary>
    public int Tier => Kind switch
    {
        WaitingKind.Approval or WaitingKind.Decision or WaitingKind.Account => 0,
        WaitingKind.Review or WaitingKind.Card or WaitingKind.Ward => 1,
        _ => 2,
    };

    /// <summary>
    /// The words after the actor, such as "asks you to approve the staging deploy". With no actor it is the whole sentence: the
    /// count's sentence for a count, else the model's text or a sentence about the subject.
    /// </summary>
    public string Predicate => Actor is null ? (IsCount ? CountSentence() : Text ?? SubjectSentence()) : Text ?? Kind switch
    {
        WaitingKind.Approval => "asks you to approve " + Subject,
        WaitingKind.Decision => "needs your decision on " + Subject,
        WaitingKind.Account => "needs you to create an account on " + Subject,
        WaitingKind.Review => "asks you to review " + Subject,
        WaitingKind.Card => "put " + Subject + " in Review for you",
        WaitingKind.Ward => "is in the Psych Ward after " + Subject,
        WaitingKind.Mention => "mentioned you in " + Subject,
        _ => Subject,
    };

    /// <summary>The whole sentence, such as "Charles asks you to approve the staging deploy".</summary>
    public string Sentence => Actor is null ? Predicate : Actor + " " + Predicate;

    // A list item with no actor: the subject leads.
    private string SubjectSentence() => Kind switch
    {
        WaitingKind.Approval => Capitalise(Subject) + " needs your approval",
        WaitingKind.Decision => Capitalise(Subject) + " needs your decision",
        WaitingKind.Account => "An account on " + Subject + " needs you",
        WaitingKind.Review => Capitalise(Subject) + " is waiting for your review",
        WaitingKind.Card => Capitalise(Subject) + " is waiting in Review",
        WaitingKind.Ward => "An agent is in the Psych Ward after " + Subject,
        WaitingKind.Mention => "You were mentioned in " + Subject,
        _ => Capitalise(Subject),
    };

    private static string Capitalise(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    // A count with no actor. The number leads, so the row reads as a sentence and not as a label with a figure.
    private string CountSentence()
    {
        var n = Count.ToString(CultureInfo.InvariantCulture);
        var one = Count == 1;
        return Kind switch
        {
            WaitingKind.Approval => one ? "1 approval is waiting for your answer" : n + " approvals are waiting for your answer",
            WaitingKind.Decision => one ? "1 decision is waiting for you" : n + " decisions are waiting for you",
            WaitingKind.Account => one ? "1 account request needs you" : n + " account requests need you",
            WaitingKind.Review => one ? "1 pull request is waiting for your review" : n + " pull requests are waiting for your review",
            WaitingKind.Card => one ? "1 card is waiting in Review" : n + " cards are waiting in Review",
            WaitingKind.Ward => one ? "1 agent is in the Psych Ward" : n + " agents are in the Psych Ward",
            WaitingKind.Mention => one ? "You have 1 unread mention" : "You have " + n + " unread mentions",
            _ => Text ?? Subject + ": " + n,
        };
    }

    /// <summary>The kind named by the model's <c>kind</c> string; unknown names are <see cref="WaitingKind.Other"/>.</summary>
    public static WaitingKind KindOf(string name) => name switch
    {
        "approval" => WaitingKind.Approval,
        "decision" => WaitingKind.Decision,
        "account" => WaitingKind.Account,
        "review" => WaitingKind.Review,
        "card" => WaitingKind.Card,
        "ward" => WaitingKind.Ward,
        "mention" => WaitingKind.Mention,
        _ => WaitingKind.Other,
    };

    /// <summary>
    /// Puts the queue in the order the person should act: urgent items first, then by <see cref="Tier"/>, then the one that has waited
    /// longest (items with no time after timed ones), and the model's order last.
    /// </summary>
    public static IReadOnlyList<WaitingItem> Order(IEnumerable<WaitingItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items
            .Select((item, index) => (item, index))
            .OrderByDescending(x => x.item.Urgent)
            .ThenBy(x => x.item.Tier)
            .ThenBy(x => x.item.At is null)
            .ThenBy(x => x.item.At ?? DateTimeOffset.MaxValue)
            .ThenBy(x => x.index)
            .Select(x => x.item)
            .ToArray();
    }
}

/// <summary>
/// A sentence that names its actor, for "While you were away" and "Agents and board", such as "Charles is working on the theme
/// applier". From the model's optional <c>away</c> and <c>agents</c> lists.
/// </summary>
/// <param name="Actor">The member's display name.</param>
/// <param name="Hue">The member's index in the hue family.</param>
/// <param name="IsAgent">True for an agent.</param>
/// <param name="Text">The words after the name.</param>
/// <param name="At">When it happened, or null.</param>
public sealed record ActorLine(string Actor, int Hue, bool IsAgent, string Text, DateTimeOffset? At = null)
{
    /// <summary>The whole sentence.</summary>
    public string Sentence => Actor + " " + Text;
}
