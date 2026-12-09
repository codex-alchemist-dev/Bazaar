-- column_seal/0002: let the runtime role move a column DEK's wrap to another KEK generation (docs/design/14 "Retired generation cleanup and the
-- re-wrap pass", PROPOSED; docs/design/63 section 9). The re-wrap pass replaces wrapped_dek and kek_id of a live or retired row in one UPDATE
-- (compare-and-set on the old wrap); nothing else about a row changes after insert except retired_at.

GRANT UPDATE (wrapped_dek, kek_id) ON column_dek TO bazaar_app;
