namespace Bazaar.Diagnostics.Ingestion;

/// <summary>The state of a report's symbols, stored as <c>symbols_state</c> (doc 43, section 12.1 step 6).</summary>
public enum SymbolsState
{
    /// <summary>The release symbol bundle for the build id resolved the flagged frame.</summary>
    Resolved,

    /// <summary>No symbols were found. The report is still kept.</summary>
    Missing,
}
