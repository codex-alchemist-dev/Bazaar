namespace Bazaar.Client.Observatory;

/// <summary>Whether the server has an Observatory the client may read (docs/design/23, Client views).</summary>
public enum ObservatoryFeedStatus
{
    /// <summary>The card came back.</summary>
    Available,

    /// <summary>The server has no Observatory module (404, or 503 while its readers are not composed). The pane says so and shows no figures.</summary>
    ModuleAbsent,

    /// <summary>The server refused this caller (401 or 403).</summary>
    Forbidden,

    /// <summary>The server could not be reached or answered something unexpected.</summary>
    Unreachable,
}

/// <summary>One labelled figure, for example "Calls" with "42" or a lane with its state.</summary>
public sealed record ObservatoryRow(string Label, string Value);

/// <summary>A titled group of rows: "Usage today", "By source", "By agent" or "Lanes".</summary>
public sealed record ObservatorySectionView(string Title, IReadOnlyList<ObservatoryRow> Rows);

/// <summary>One read of the Observatory card.</summary>
/// <param name="Status">What the read found.</param>
/// <param name="Sections">The server's sections in its order. Empty unless <paramref name="Status"/> is <see cref="ObservatoryFeedStatus.Available"/>.</param>
public sealed record ObservatorySnapshot(ObservatoryFeedStatus Status, IReadOnlyList<ObservatorySectionView> Sections)
{
    /// <summary>A snapshot with no sections and the given status.</summary>
    public static ObservatorySnapshot Of(ObservatoryFeedStatus status) => new(status, []);
}

/// <summary>The client's seam to the Observatory route. The HTTP implementation is <see cref="HttpObservatoryFeed"/>; a head or a test may supply another.</summary>
public interface IObservatoryFeed
{
    /// <summary>Reads the card. Never throws for a server problem; the status says what happened.</summary>
    ValueTask<ObservatorySnapshot> ReadAsync(CancellationToken cancellationToken);
}
