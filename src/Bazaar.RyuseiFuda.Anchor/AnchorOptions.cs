namespace Bazaar.RyuseiFuda.Anchor;

/// <summary>Operator configuration under <c>Bazaar:ObjectiveAnchor</c> (docs/design/93, section 9 [PROPOSED]).</summary>
public sealed class AnchorOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:ObjectiveAnchor";

    /// <summary>Whether project-GC turns carry the objective pin. Default true; inert without intake objectives.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Whether the pin adds the drift sentence when the thread has left the objectives. Default true.</summary>
    public bool DriftNudge { get; set; } = true;

    /// <summary>Most objectives named in the pin.</summary>
    public int MaxObjectives { get; set; } = 5;

    /// <summary>How many of the latest readable messages the drift test looks at.</summary>
    public int DriftWindow { get; set; } = 6;

    /// <summary>The fewest messages in the window before drift is judged at all.</summary>
    public int DriftMinMessages { get; set; } = 3;

    /// <summary>The fewest significant words in the window before drift is judged at all, so chit-chat is not nudged.</summary>
    public int DriftMinWords { get; set; } = 8;
}
