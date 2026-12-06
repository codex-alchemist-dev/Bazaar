-- Stream reads page by the event number of the current version of each message. Without an index on (gc_id, seq) a page has to
-- visit every version of the GC (audit 2026-11-30, scaling). The index is created on the partitioned parent, so every hash
-- partition gets one. A read-side prefilter that uses it is a separate change. Own namespace, because common/ is frozen.
CREATE INDEX IF NOT EXISTS gc_message_version_gc_seq_idx ON gc_message_version (gc_id, seq);
