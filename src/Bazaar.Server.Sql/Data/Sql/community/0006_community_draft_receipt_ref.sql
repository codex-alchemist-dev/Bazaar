-- 0006: community_draft.external_ref (doc 52 forges split, the neutral forge provider). Owner: forge consumers.
--
-- The GitHub bridge now opens draft pull requests through the neutral forge provider, whose result has no GraphQL node id, so a
-- new receipt's external id is "owner/repo#number". Receipts posted before that carry the node id in external_id. Nothing is
-- rewritten: external_id keeps what was posted, and external_ref holds the "owner/repo#number" form so a lookup by either form
-- finds the same draft (NpgsqlCommunityDraftStore.FindByReceiptAsync).
--
-- Backfill: the old row does not store the repository name next to the node id, but it does store the pull request URL the receipt
-- returned (url, "https://github.com/owner/repo/pull/n"). The reference is derived from that URL only. A row with no matching URL
-- gets no reference and is still found by its node id. community_action is append-only and is not touched.

ALTER TABLE community_draft ADD COLUMN external_ref text;

UPDATE community_draft
   SET external_ref = substring(url FROM '^https://github\.com/([^/]+/[^/]+)/pull/[0-9]+')
                      || '#' || substring(url FROM '^https://github\.com/[^/]+/[^/]+/pull/([0-9]+)')
 WHERE external_id IS NOT NULL
   AND position('#' IN external_id) = 0
   AND url ~ '^https://github\.com/[^/]+/[^/]+/pull/[0-9]+';

CREATE INDEX community_draft_external_id ON community_draft (external_id) WHERE external_id IS NOT NULL;
CREATE INDEX community_draft_external_ref ON community_draft (external_ref) WHERE external_ref IS NOT NULL;
