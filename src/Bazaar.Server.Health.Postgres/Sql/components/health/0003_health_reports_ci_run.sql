-- Health report kind ci_run (docs/design/25, PROPOSED): one finished build or test run, content {"passed": bool}. It is the local path
-- for the dashboard's build health when no forge feeds CI results. Component migration 0003 in the health namespace.
ALTER TABLE health_reports DROP CONSTRAINT health_reports_kind_check;
ALTER TABLE health_reports ADD CONSTRAINT health_reports_kind_check CHECK (kind IN ('coverage', 'analyzer', 'package_audit', 'ci_run'));
