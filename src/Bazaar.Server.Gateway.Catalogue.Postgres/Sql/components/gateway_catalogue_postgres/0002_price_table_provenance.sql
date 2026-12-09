-- price_table provenance (docs/design/23-observatory-and-usage.md, "Price provenance" [PROPOSED]). Owner: gateway-catalogue-postgres.
-- Each price row may carry the https URL it was read from and the date it was last confirmed against it. Both stay NULL for a row
-- with no recorded source; such a row is an estimate, never verified. Bazaar never fills them in itself. The table stays append-only
-- (INSERT and SELECT grants from 0001 are unchanged): re-confirming a price is a new table version, not an edit.

ALTER TABLE price_table ADD COLUMN source_url   text NULL CHECK (source_url IS NULL OR (length(source_url) BETWEEN 9 AND 2048 AND source_url LIKE 'https://%'));
ALTER TABLE price_table ADD COLUMN confirmed_on date NULL;
