-- Durable spool of accepted memory writes (docs/design/08-memory-system.md section 3). A write is spooled before the queue accepts it
-- and removed once its batch has committed to the Vault, so a restart between the two loses nothing. Namespace constellation.
CREATE TABLE constellation_memory_spool (
    seq                bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    write_id           uuid        NOT NULL UNIQUE,
    path               text        NOT NULL CHECK (path <> ''),
    content            text        NOT NULL,
    gc_id              text,
    task_id            text,
    validation_summary text        NOT NULL,
    stored_at          timestamptz NOT NULL DEFAULT now()
);

GRANT SELECT, INSERT, DELETE ON constellation_memory_spool TO bazaar_app;
