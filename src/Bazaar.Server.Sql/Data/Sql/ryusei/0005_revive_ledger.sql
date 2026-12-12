-- Resume of stalled In progress cards (doc 12 [PROPOSED]): the durable ledger of resume wakes and the offer exclusions.
-- Owner: Bazaar.RyuseiFuda.Revive, through ports in Bazaar.RyuseiFuda. No foreign keys: a card or agent may be gone while its history stays.

-- One row per resume wake. (task_id, n) is the wake's source key kanban:resume:<task>:<n>, so a duplicate means another pass took the number.
CREATE TABLE revive_resume (
    task_id      uuid        NOT NULL,
    n            integer     NOT NULL CHECK (n >= 1),
    agent_id     uuid        NOT NULL,
    card_version bigint      NOT NULL CHECK (card_version >= 1),
    at           timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (task_id, n)
);
CREATE INDEX revive_resume_at_idx ON revive_resume (at);

-- An agent kept from being offered a card by Dispatch until `until`, after the card was handed back to Ready.
CREATE TABLE card_offer_exclusion (
    task_id  uuid        NOT NULL,
    agent_id uuid        NOT NULL,
    until    timestamptz NOT NULL,
    PRIMARY KEY (task_id, agent_id)
);

GRANT SELECT, INSERT ON revive_resume TO bazaar_app;
GRANT SELECT, INSERT, UPDATE ON card_offer_exclusion TO bazaar_app;
