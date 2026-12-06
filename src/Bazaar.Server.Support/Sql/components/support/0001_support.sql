-- Support (docs/design/77-status-incidents-and-support.md section 16). Owner: component support.
-- Component migration 0001 in the support namespace.
-- Ticket bodies are personal data (doc 77 section 14). support_message is append-only: the module issues no update or delete for it,
-- and an edit is a new revision row.

CREATE TABLE support_ticket (
    id           text        PRIMARY KEY CHECK (id ~ '^TKT-[0-9A-HJKMNP-TV-Z]{12}$'),
    created_by   text        NOT NULL,
    category     text        NOT NULL CHECK (category IN ('Problem', 'Question', 'AccessRequest', 'PlatformProblem', 'Feedback')),
    subject      text        NOT NULL CHECK (length(subject) BETWEEN 1 AND 200),
    status       text        NOT NULL CHECK (status IN ('Open', 'InProgress', 'Resolved', 'Closed')),
    assigned_to  text        NULL,
    agent_origin boolean     NOT NULL DEFAULT false,
    created_at   timestamptz NOT NULL,
    updated_at   timestamptz NOT NULL,
    resolved_at  timestamptz NULL,
    CHECK (agent_origin = (created_by LIKE 'agent:%'))
);

CREATE INDEX support_ticket_created_by ON support_ticket (created_by, status);
CREATE INDEX support_ticket_sweep ON support_ticket (status, updated_at);
CREATE INDEX support_ticket_unassigned ON support_ticket (created_at) WHERE assigned_to IS NULL AND status = 'Open';

CREATE TABLE support_message (
    ticket_id  text        NOT NULL REFERENCES support_ticket (id),
    seq        bigint      NOT NULL,
    revision   integer     NOT NULL CHECK (revision >= 1),
    author     text        NOT NULL,
    visibility text        NOT NULL CHECK (visibility IN ('Public', 'Internal')),
    body       text        NOT NULL,
    posted_at  timestamptz NOT NULL,
    PRIMARY KEY (ticket_id, seq, revision)
);

CREATE TABLE support_link (
    ticket_id text        NOT NULL REFERENCES support_ticket (id),
    kind      text        NOT NULL CHECK (kind IN ('PullRequest', 'Gc', 'GcMessage', 'CrashReport', 'KodoIncident', 'KodoAlert',
                                                   'StatusIncident', 'KanbanCard', 'VaultNote', 'AuditEvent', 'AccessRequest', 'Module', 'Blob')),
    ref       text        NOT NULL CHECK (length(ref) BETWEEN 1 AND 256),
    added_by  text        NOT NULL,
    added_at  timestamptz NOT NULL,
    PRIMARY KEY (ticket_id, kind, ref)
);

-- The event log carries the ticket id and kind only, never message bodies.
CREATE TABLE support_event (
    seq       bigserial   PRIMARY KEY,
    ticket_id text        NOT NULL,
    kind      text        NOT NULL,
    actor     text        NOT NULL,
    at        timestamptz NOT NULL
);
