-- Drops the orphaned decision_links table of company_memory/0001 (Bazaar.Server.Sql). Nothing reads or writes it: the decision
-- chain index is decision_link (0002, singular), a derived index rebuilt from the Vault decision files (doc 25, Company Memory).
-- 0001 stays in place, because an applied migration keeps its identity; this migration only removes its table.

DROP TABLE IF EXISTS decision_links;
