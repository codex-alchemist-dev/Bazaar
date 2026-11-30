-- identity/0002: copy marker for the secret store unification (docs/design/14 "One secret store", DECISIONS-LOG round 44).
--
-- credential and soul_dek are retired in three steps: copy, switch readers, drop in a later migration. This is the copy step's
-- bookkeeping. The host copies each live row into ISecretStore at start, reads the copy back, and only then sets copied_at.
-- Legacy rows are never changed or deleted by the copy. The later drop migration refuses to run while a live row has no copied_at.

ALTER TABLE credential ADD COLUMN copied_at timestamptz NULL;
ALTER TABLE soul_dek   ADD COLUMN copied_at timestamptz NULL;
