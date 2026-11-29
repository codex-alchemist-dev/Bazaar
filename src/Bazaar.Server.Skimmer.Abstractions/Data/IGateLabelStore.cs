namespace Bazaar.Server.Skimmer.Data;

/// <summary>Where agent flags are written as <c>gate_labels</c> rows (doc 13, "Feedback"). The Postgres provider implements it.</summary>
public interface IGateLabelStore
{
    /// <summary>Adds one label to a decision.</summary>
    Task InsertAsync(NewGateLabel label, CancellationToken ct);
}
