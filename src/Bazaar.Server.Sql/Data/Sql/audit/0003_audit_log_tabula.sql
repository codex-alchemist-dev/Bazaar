-- 0003: audit_log moves onto Cdax.Tabula (doc 48 section 5.5a, PROPOSED; docs 81 and 85).
--
-- Existing rows are never rewritten (the table refuses UPDATE and DELETE). They keep hash_format 1, the pre-Tabula
-- encoding, which the documented legacy verifier (LegacyAuditChain) still checks. New rows are hash_format 2: Cdax.Tabula's
-- ChainHasher on chain 'bazaar.audit', which also covers on_behalf_of. A verifier reads each row's format, so one chain may
-- mix formats and prev_hash stays continuous across the cut-over.
--
-- ADD COLUMN with a constant default is a catalogue-only change: it does not rewrite rows and does not fire the row triggers.
-- bazaar_app already holds table-level INSERT and SELECT, which cover the new columns.

ALTER TABLE audit_log ADD COLUMN on_behalf_of text;
ALTER TABLE audit_log ADD COLUMN hash_format smallint NOT NULL DEFAULT 1 CHECK (hash_format IN (1, 2));
