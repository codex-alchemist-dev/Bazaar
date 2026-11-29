namespace Bazaar.Server.Fun.Vent;

/// <summary>The taint facts the drafter needs about the session that wrote the vent (doc 15; C06).</summary>
/// <param name="HardTainted">The session has seen external content (hard taint).</param>
/// <param name="SourceSoftTainted">The agent text came from a softly tainted source session.</param>
public sealed record VentTaint(bool HardTainted, bool SourceSoftTainted);

/// <summary>The raw fields of a vent before sanitizing.</summary>
/// <param name="WhatHappened">What happened, by GC sequence reference.</param>
/// <param name="WhatWouldChange">What the agent would change.</param>
/// <param name="Unsure">What the agent is unsure of.</param>
public sealed record VentInput(string WhatHappened, string WhatWouldChange, string Unsure);
