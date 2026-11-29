namespace Bazaar.Server.Fun.Mirror;

/// <summary><c>mirror.model_source</c> values (doc 26 §5, Settings table).</summary>
public enum MirrorModelSource
{
    /// <summary>Local model or server-side heuristics (default).</summary>
    Local,

    /// <summary>Hosted model approved by operator.</summary>
    OperatorApprovedHosted,
}
