-- Aligns the principal_kind CHECK with Cdax.Core.PrincipalKind as PostgresHandoffCodeStore stores it (User is stored as 'Human'):
-- the System kind was missing, so a handoff code for the host's own principal violated handoff_code_principal_kind_check.
-- Numbered 0003 so a concurrent 0002 (admin sessions) does not collide.

ALTER TABLE handoff_code DROP CONSTRAINT handoff_code_principal_kind_check;
ALTER TABLE handoff_code ADD CONSTRAINT handoff_code_principal_kind_check
    CHECK (principal_kind IN ('Human', 'Agent', 'Service', 'System'));
