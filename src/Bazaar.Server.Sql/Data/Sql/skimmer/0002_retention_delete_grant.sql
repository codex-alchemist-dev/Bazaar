-- The retention job (doc 13, Retention, PROPOSED) deletes old rows from the two derived Skimmer tables. 0016 granted nothing,
-- so a restricted app role could not delete. This grants DELETE on exactly these two tables; the GC log stays append-only.
GRANT DELETE ON wake_decisions, gate_labels TO bazaar_app;
