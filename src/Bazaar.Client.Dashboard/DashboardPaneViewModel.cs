using System.Globalization;
using System.Text.Json;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Dashboard;

/// <summary>A labelled figure on the dashboard, for example "Unread GCs" with "3".</summary>
public sealed record DashboardItem(string Label, string Value)
{
    /// <summary>The value as a count when it is a whole number of zero or more, for example "3"; otherwise null.</summary>
    public int? Count => int.TryParse(Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;
}

/// <summary>A titled group of items, for example "Awaiting you".</summary>
public sealed record DashboardSection(string Title, IReadOnlyList<DashboardItem> Items);

/// <summary>
/// Start-screen dashboard of what changed while away (doc 28 start screen, doc 101 section 1.1). Model:
/// <c>{ "sections": [ { "title": "...", "items": [ { "label": "...", "value": "..." } ] } ] }</c>, the server's "since last seen"
/// answer, plus three optional lists that name people: <c>waiting</c> (the decision queue: <c>kind</c>, <c>subject</c>, <c>actor</c>,
/// <c>hue</c>, <c>agent</c>, <c>at</c>, <c>urgent</c>, and optionally <c>text</c>, <c>keys</c> and <c>pane</c>), <c>away</c> and
/// <c>agents</c> (each <c>actor</c>, <c>hue</c>, <c>agent</c>, <c>text</c>, <c>at</c>). Without <c>waiting</c> the queue is built
/// from the counts of the "Awaiting you" section (<see cref="DashboardDigest"/>).
/// </summary>
public sealed class DashboardPaneViewModel : IPaneViewModel
{
    private readonly Func<WaitingItem, bool>? _open;

    /// <param name="descriptor">The pane descriptor with the model.</param>
    /// <param name="open">Opens where a queue item lives (the module shows its pane); returns false when it could not.</param>
    public DashboardPaneViewModel(PaneDescriptor descriptor, Func<WaitingItem, bool>? open = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        _open = open;
        Kind = descriptor.Kind;
        Title = descriptor.Title;
        Sections = PaneValues.Array(descriptor.Model, "sections")
            .EnumerateArray()
            .Select(ReadSection)
            .ToArray();
        Waiting = Optional(descriptor.Model, "waiting", ReadWaiting);
        Away = Optional(descriptor.Model, "away", ReadLine);
        Agents = Optional(descriptor.Model, "agents", ReadLine);
    }

    public string Kind { get; }

    public string Title { get; }

    public IReadOnlyList<DashboardSection> Sections { get; private set; }

    /// <summary>The model's decision queue as it came, or null when the model has no <c>waiting</c> list (an empty list is a list).</summary>
    public IReadOnlyList<WaitingItem>? Waiting { get; }

    /// <summary>Who did what while the person was away, or null when the model has none.</summary>
    public IReadOnlyList<ActorLine>? Away { get; }

    /// <summary>Who is working on what, or null when the model has none.</summary>
    public IReadOnlyList<ActorLine>? Agents { get; }

    /// <summary>Raised after <see cref="Update"/> changed a figure, with the section title and the item label.</summary>
    public event EventHandler<DashboardItemChanged>? ItemChanged;

    /// <summary>Raised by <see cref="Open"/> with the item the person opened.</summary>
    public event EventHandler<WaitingItem>? Opened;

    /// <summary>
    /// Sets one figure to a new value, for example when the server's "since last seen" figures move. Returns false when the section or
    /// item is not on the dashboard or the value is the same. Call on the UI thread.
    /// </summary>
    public bool Update(string sectionTitle, string label, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var sections = Sections.ToArray();
        for (var s = 0; s < sections.Length; s++)
        {
            if (sections[s].Title != sectionTitle) continue;
            var items = sections[s].Items.ToArray();
            for (var i = 0; i < items.Length; i++)
            {
                if (items[i].Label != label) continue;
                if (items[i].Value == value) return false;
                items[i] = items[i] with { Value = value };
                sections[s] = sections[s] with { Items = items };
                Sections = sections;
                ItemChanged?.Invoke(this, new DashboardItemChanged(sectionTitle, items[i]));
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Opens where <paramref name="item"/> lives: raises <see cref="Opened"/>, then asks the opener the module gave. Returns false when
    /// there is no opener or it could not open the item.
    /// </summary>
    public bool Open(WaitingItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Opened?.Invoke(this, item);
        return _open?.Invoke(item) ?? false;
    }

    private static DashboardSection ReadSection(JsonElement section)
    {
        if (section.ValueKind != JsonValueKind.Object)
        {
            throw new PaneModelException("each dashboard section must be an object");
        }

        var items = PaneValues.Array(section, "items")
            .EnumerateArray()
            .Select(item => item.ValueKind == JsonValueKind.Object
                ? new DashboardItem(PaneValues.RequiredString(item, "label"), PaneValues.Scalar(item, "value"))
                : throw new PaneModelException("each dashboard item must be an object"))
            .ToArray();

        return new DashboardSection(PaneValues.RequiredString(section, "title"), items);
    }

    private static T[]? Optional<T>(JsonElement model, string name, Func<JsonElement, T> read)
    {
        if (!model.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        return PaneValues.Array(model, name).EnumerateArray().Select(element => element.ValueKind == JsonValueKind.Object
            ? read(element)
            : throw new PaneModelException($"each dashboard '{name}' entry must be an object")).ToArray();
    }

    private static WaitingItem ReadWaiting(JsonElement item)
    {
        var text = OptionalString(item, "text");
        return new WaitingItem(
            WaitingItem.KindOf(PaneValues.RequiredString(item, "kind")),
            text is null ? PaneValues.RequiredString(item, "subject") : OptionalString(item, "subject") ?? string.Empty,
            OptionalString(item, "actor"),
            OptionalInt(item, "hue"),
            PaneValues.Flag(item, "agent"),
            OptionalTime(item, "at"),
            Urgent: PaneValues.Flag(item, "urgent"),
            Text: text,
            KeysOverride: OptionalString(item, "keys"),
            PaneOverride: OptionalString(item, "pane"));
    }

    private static ActorLine ReadLine(JsonElement line) => new(
        PaneValues.RequiredString(line, "actor"),
        OptionalInt(line, "hue"),
        PaneValues.Flag(line, "agent"),
        PaneValues.RequiredString(line, "text"),
        OptionalTime(line, "at"));

    private static string? OptionalString(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? PaneValues.RequiredString(parent, name) : null;

    private static int OptionalInt(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? PaneValues.RequiredInt(parent, name) : 0;

    private static DateTimeOffset? OptionalTime(JsonElement parent, string name)
    {
        var text = OptionalString(parent, name);
        if (text is null) return null;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at
            : throw new PaneModelException($"model field '{name}' must be an ISO 8601 time");
    }
}

/// <summary>A dashboard figure that changed after the dashboard was built.</summary>
/// <param name="SectionTitle">Title of the section holding the item.</param>
/// <param name="Item">The item with its new value.</param>
public sealed record DashboardItemChanged(string SectionTitle, DashboardItem Item);
