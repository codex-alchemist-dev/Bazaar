-- Diagnostic baselines and findings (doc 74 section 7). Samples are kept in memory only (a ring per operation); only the declared
-- baseline and the last finding are stored. No arguments, output or paths are ever stored.

CREATE TABLE diagnostic_baseline (
    service   text NOT NULL CHECK (btrim(service) <> ''),
    operation text NOT NULL CHECK (btrim(operation) <> ''),
    expected  text NOT NULL CHECK (expected IN ('cpu_bound', 'io_bound', 'network_bound', 'memory_bound', 'negligible', 'indeterminate')),
    PRIMARY KEY (service, operation)
);

CREATE TABLE diagnostic_finding (
    service      text NOT NULL,
    operation    text NOT NULL,
    baseline     text NOT NULL,
    observed     text NOT NULL,
    sample_count integer NOT NULL CHECK (sample_count >= 0),
    degraded     boolean NOT NULL,
    detail       text NOT NULL DEFAULT '',
    found_at     timestamptz NOT NULL,
    PRIMARY KEY (service, operation)
);
