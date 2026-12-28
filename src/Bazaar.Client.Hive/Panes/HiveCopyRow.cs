namespace Bazaar.Client.Hive.Panes;

/// <summary>The lifecycle state of one Hive copy. <c>inReview</c> copies wait for the review window to end.</summary>
public enum HiveCopyState
{
    InReview,
    Active,
    Deprecated,
}

/// <summary>
/// One copy row. <see cref="Line"/> is the label the view shows: origin project, origin kind, trust and state. A deprecated
/// copy stays in the list and carries a visible marker; it is never hidden.
/// </summary>
public sealed record HiveCopyRow(
    string Path,
    string OriginProject,
    string OriginKind,
    string Trust,
    HiveCopyState State,
    string? ReviewUntil)
{
    public bool IsDeprecated => State == HiveCopyState.Deprecated;

    public string StateText => State switch
    {
        HiveCopyState.Active => "active",
        HiveCopyState.Deprecated => "deprecated",
        _ => $"in review until {ReviewUntil}",
    };

    /// <summary>The row as a sentence: "Deprecated: hive/x.md, from alpha (procedural), trust T2" for a deprecated copy.</summary>
    public string Line =>
        (IsDeprecated ? "Deprecated: " : string.Empty)
        + $"{Path}, from {OriginProject} ({OriginKind}), trust {Trust}"
        + (IsDeprecated ? string.Empty : $", {StateText}");
}
