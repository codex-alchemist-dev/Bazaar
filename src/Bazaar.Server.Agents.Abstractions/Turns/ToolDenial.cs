namespace Bazaar.Server.Agents.Turns;

/// <summary>
/// The model-visible form of a refused or held tool call (doc 17, "Typed denial and permission snapshot").
/// <see cref="Reason"/> is a closed code: a PolicyReason name, or one of the dispatcher's fixed codes. <see cref="NeededTier"/>
/// names what the action would need (<c>human</c> or <c>owner_approval</c>), and is null when no tier unlocks it.
/// <see cref="CanRequestApproval"/> lets the model ask once for an owner approval. The record is information only: it grants
/// nothing, and it never carries policy text or a taint source.
/// </summary>
public sealed record ToolDenial(string Reason, string? NeededTier, bool CanRequestApproval);
