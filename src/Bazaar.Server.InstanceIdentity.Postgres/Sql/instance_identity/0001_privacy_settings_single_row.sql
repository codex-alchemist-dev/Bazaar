-- One instance, one privacy_settings row (docs/design/48 section 12, PROPOSED). The constant expression makes every row collide on the
-- same key, so the insert in the store (ON CONFLICT DO NOTHING) cannot create a second id, even from two racing processes.
-- The table came with remote/0001 and was never written before this module, so the index cannot meet existing duplicates.
CREATE UNIQUE INDEX privacy_settings_single_row ON privacy_settings ((true));

-- The runtime role reads the id and creates it once. It may not change or delete it: the id never changes.
GRANT SELECT, INSERT ON privacy_settings TO bazaar_app;
