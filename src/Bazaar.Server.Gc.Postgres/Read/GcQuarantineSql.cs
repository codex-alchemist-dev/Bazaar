namespace Bazaar.Server.Gc.Postgres;

/// <summary>
/// The SQL form of "quarantined" for a GC message (doc 01, "Provenance and trust"; doc 15, "Quarantine"). A message is quarantined
/// when any of its events carries <c>source_trust = 'quarantined'</c>, or a <c>quarantine</c> event targets any of its events.
/// Quarantine sticks across edits: once flagged, no version of the message reaches an agent.
/// </summary>
internal static class GcQuarantineSql
{
    /// <summary>A boolean expression that is true when the message row aliased <paramref name="alias"/> (with <c>gc_id</c> and <c>message_id</c>) is not quarantined.</summary>
    public static string NotQuarantined(string alias) =>
        $"""
        NOT EXISTS (SELECT 1 FROM gc_event qv WHERE qv.gc_id = {alias}.gc_id AND qv.message_id = {alias}.message_id AND qv.source_trust = 'quarantined')
        AND NOT EXISTS (SELECT 1 FROM gc_event qe JOIN gc_event qt ON qt.gc_id = qe.gc_id AND qt.seq = qe.target_seq
                        WHERE qe.gc_id = {alias}.gc_id AND qe.kind = 'quarantine' AND qt.message_id = {alias}.message_id)
        """;
}
