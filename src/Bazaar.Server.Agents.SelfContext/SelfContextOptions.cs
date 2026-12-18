namespace Bazaar.Server.Agents.SelfContext;

/// <summary>Settings of the editable working context, under <c>Bazaar:Agents:SelfContext</c> (doc 06 "Harness profiles" item 4).</summary>
public sealed class SelfContextOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:Agents:SelfContext";

    /// <summary>Whether a turn keeps an editable working context at all. Default true; a turn also needs the context tools in its allowlist.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The working note is written to Constellation memory every this many recorded steps, and when the turn ends. Default 10 (the Vault commits in batches).</summary>
    public int MirrorEverySteps { get; set; } = 10;

    /// <summary>The longest working note body, in characters; a longer history is cut from the middle. Default 100000.</summary>
    public int MirrorMaxChars { get; set; } = 100_000;

    /// <summary>Checks the values.</summary>
    public void Validate()
    {
        if (MirrorEverySteps < 1)
            throw new InvalidOperationException($"{SectionName}:MirrorEverySteps must be at least 1.");
        if (MirrorMaxChars < 1000)
            throw new InvalidOperationException($"{SectionName}:MirrorMaxChars must be at least 1000.");
    }
}
