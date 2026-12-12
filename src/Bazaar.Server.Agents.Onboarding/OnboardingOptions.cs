namespace Bazaar.Server.Agents.Onboarding;

/// <summary>Operator configuration under <c>Bazaar:Onboarding</c> (doc 06, "Onboarding of hired agents" [PROPOSED]).</summary>
public sealed class OnboardingOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:Onboarding";

    /// <summary>Whether a hired agent onboards before it takes work. Off leaves a hire in Created, as before. Default true.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Time between passes that activate finished agents and repair lost items.</summary>
    public TimeSpan PassInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Most objectives shown to the agent.</summary>
    public int MaxObjectives { get; set; } = 5;

    /// <summary>Most cards listed per column (Ready, In progress) in the board brief.</summary>
    public int MaxCardsPerColumn { get; set; } = 5;

    /// <summary>Throws when a value would make the pass spin or the brief empty.</summary>
    public void Validate()
    {
        Require(PassInterval >= TimeSpan.FromSeconds(1), nameof(PassInterval));
        Require(MaxObjectives >= 1, nameof(MaxObjectives));
        Require(MaxCardsPerColumn >= 1, nameof(MaxCardsPerColumn));
    }

    private static void Require(bool ok, string name)
    {
        if (!ok)
        {
            throw new InvalidOperationException($"{SectionName}:{name} is out of range.");
        }
    }
}
