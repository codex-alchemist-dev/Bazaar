-- Lexical memory seeds also match the note title (docs/design/64-gpu-graph-retrieval.md section 3A.1, PROPOSED amendment).
-- An expression index over vault_docs.title: the body index (vault_blocks.tsv) is untouched, so no reindex is needed
-- and a title edit is indexed by Postgres itself.
CREATE INDEX IF NOT EXISTS vault_docs_title_tsv_idx ON vault_docs USING gin (to_tsvector('english', title));
