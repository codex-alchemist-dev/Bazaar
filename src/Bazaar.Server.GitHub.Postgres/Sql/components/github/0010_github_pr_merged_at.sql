-- PROPOSED (doc 21, "Merged-PR and revert facts for the outcome ledger"): when the PR merged. Set by the PR service from a
-- pull_request closed event with merged true, using the event's update time, and never moved once set. Idempotent.
ALTER TABLE github_pr ADD COLUMN IF NOT EXISTS merged_at timestamptz;

-- The revert fact looks a PR up by repository name and number.
CREATE INDEX IF NOT EXISTS github_pr_repo_number_idx ON github_pr (repo_full_name, number);
