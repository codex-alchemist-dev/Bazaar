-- Fixes the id checks of migration 0001. Postgres regular expressions allow a repetition count of at most 255, so '{1,256}' is an
-- "invalid repetition count" error and every insert into module_trusted_key failed: the durable trust store could not store a key.
-- The same rule (printable ASCII without spaces, 1 to 256 characters, doc 48 section 1) is written as a length check plus a character class.

ALTER TABLE module_trusted_key DROP CONSTRAINT module_trusted_key_key_id_check;
ALTER TABLE module_trusted_key DROP CONSTRAINT module_trusted_key_publisher_id_check;
ALTER TABLE module_trusted_key
    ADD CONSTRAINT module_trusted_key_key_id_check CHECK (char_length(key_id) BETWEEN 1 AND 256 AND key_id ~ '^[!-~]+$'),
    ADD CONSTRAINT module_trusted_key_publisher_id_check CHECK (char_length(publisher_id) BETWEEN 1 AND 256 AND publisher_id ~ '^[!-~]+$');
