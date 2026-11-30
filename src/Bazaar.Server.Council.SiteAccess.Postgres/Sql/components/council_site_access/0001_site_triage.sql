-- Triage report of a Council site_allowlist vote (docs/design/10-council-and-voting.md, site allowlist motion; doc 59 section 7).
-- Component migration 0001 in the council_site_access namespace. One row per vote, written once when the vote opens. The runtime role
-- only reads and inserts. No free text beyond the domain and the terms link, and no personal data.

CREATE TABLE council_site_triage (
    vote_id    uuid        PRIMARY KEY,
    domain     text        NOT NULL CHECK (length(domain) BETWEEN 1 AND 255),
    terms      text        NOT NULL CHECK (length(terms) BETWEEN 1 AND 64),
    scope      text        NOT NULL CHECK (scope IN ('ReadOnly', 'Account')),
    terms_url  text        CHECK (terms_url IS NULL OR length(terms_url) <= 2048),
    created_at timestamptz NOT NULL DEFAULT now()
);
