# Migrations

Namespaces (components design section 5): each folder under `Data/Sql` is a namespace. `common/` is the shared, frozen
namespace and always runs first. A Bazaar Component owns `Data/Sql/<component_id>/` (the id with `-` replaced by `_`); component
namespaces run in dependency order, then any other folder in name order. History is keyed by `(namespace, version)`.
Version numbers are local to a namespace. Provider folders (`linux/`, `windows/`) apply only on their host.

Embedded, versioned SQL. Files are named `common/NNNN_name.sql` (or `windows/` and `linux/` for provider-specific
ones). One owner per number; never reuse or renumber a number, and never edit an applied file (the runner refuses).
The runner applies any not-yet-applied file in numeric order, even below a number already applied, so PRs may merge in any order.

## Registry

| Number | Owner | Status | Content |
|---|---|---|---|
| `0001` | G1 | merged | Core GC schema: `gc`, `gc_member`, `gc_event` (hash-partitioned), `gc_message`, `gc_message_version`, `gc_mention`, `schema_setting`, roles |
| `0002` | GW3 | PR #66 | Gateway tables (no foreign keys to GC tables) |
| `0003` | ST1 | PR #74 | `setting` table |
| `0004` | A3 | PR #69 | Audit table, app role cannot UPDATE |
| `0005` | MAIN | reserved | Cross-table foreign keys |
| `0006` | JOB1 | taken | Jobs |
| `0007` | search | PR #73 | FTS `search_document` |
| `0008` | G1b | this PR | `entry_ref`, `read_state`, `consumer_cursor`, `gc_access_request`, `person_key` and `erase_person_key`, `embedding_profile`; `gc_member` becomes insert-only with key `(gc_id, principal_id, joined_seq)` |
| `0009` | VLT4 | merged | Vault index: `vault_docs`, `vault_blocks`, `vault_block_embedding` (halfvec, dimension checked against `embedding_profile`), `vault_links`, `vault_commit`, `vault_state`; enables `vector` |
| `0010` | AR1 | PR #97 | Agent runtime: `agent`, `inbox_item`, `turn`, `turn_step`, `agent_lease` (doc 06 WP1; no cross-table foreign keys) |
| `0011` | APR1 | this PR | approval table (doc 15) |
| `0012` | KB1 | merged | Kanban: `tasks`, `task_edges`, `task_links`, `task_events` (append-only); `bazaar_app` gets column-level UPDATE on `tasks` |
| `0014` | SOUL1 | merged | `soul_versions`: append-only Soul version chain (charter SHA-256, preferences JSON, expected-version writes) |
| `0015` | INT1 | merged | `interrupt_frame`: per-agent interrupt stack (doc 24 WP5); no foreign keys to agent or GC tables |
| `0016` | SKM1 | this PR | Skimmer gate: `gate_config`, `wake_decisions`, `gate_labels` (doc 13; no `gate_run_override`, which waits on question 7); no cross-table foreign keys beyond `agent` and `gc_event` |
| `0017` | CAL1 | this PR | `calendar_event`: Company Calendar (doc 24 section 4); title stored as `(title_key_id, title_ct, title_nonce)`; `agent_id` references `agent`, no other cross-table foreign keys beyond `gc` |
| `0018` | ORG1 | this PR | `org_relation`: org edges (`reports_to`, `lent_to`), live-edge and one-`reports_to` unique indexes, cycle and read-only trigger; no foreign keys to agent or project tables |
| `org/0001` | ORG1 follow-up (doc 24 section 2) | this PR | `org_relation_write_check` replaced (common is frozen, so the file sits in the `org` namespace): the reports_to cycle raise names constraint `org_relation_no_cycle` (SQLSTATE 23514 alone is shared with the CHECK constraints). Trigger function only; no table change |
| `0013` | REP1 | merged | reputation ledger tables: `review`, `outcome_event`, `outcome_attribution`, `reviewer_calibration`, `weights_version`, `score_snapshot`, `reputation_event` (append-only) |
| `0020` | CGR | this PR | Constellation projection views over 0001, 0009 and 0012 (doc 19 WP2): `constellation_*` views and `constellation_node_rows` / `constellation_edge_rows` read functions; no tables |
| `0013` | REP1 | this PR | reputation ledger tables: `review`, `outcome_event`, `outcome_attribution`, `reviewer_calibration`, `weights_version`, `score_snapshot`, `reputation_event` (append-only) |
| `gateway/0001` | Retention (doc 48 section 9) | this PR | `gw_usage.soft_deleted_at` tombstone for retention soft delete, a partial index on it, and `bazaar_app` grants (SELECT, INSERT, DELETE, UPDATE of the tombstone column only). Always applies (no component); `UsageRepository` filters tombstoned rows |
| `remote/0001` | PAIR1 (group 32 WP1) | this PR | `human`, `device`, `refresh_credential`, `pairing_offer`, `passkey_credential`, `recovery_code`, `privacy_settings`, `privacy_request`, `approval_key` (doc 32). Applies with `RemoteComponent` (namespace `remote`) |
| `remote/0002` | PAIR1 follow-up | this PR | `pairing_offer` gains `device_label`, `device_class`, `last_polled_at` (device request shown to the approver; slow_down). Applies with `RemoteComponent` |
| `remote/0003` | PAIR1 removal (owner, 2026-11-16) | this PR | drops `pairing_offer`. Device pairing is removed; devices, refresh credentials and sign-in tables stay. Applies with `RemoteComponent` |
| `remote/0004` | Owner signature nonces (#632, doc 32 section 5a) | #632 | `owner_nonce` (single-spend nonces for owner-signed requests). Renumbered from `0003` because #622 took `remote/0003` first. Applies with `RemoteComponent` |
| `0019` | ID1 | this PR | Identity keys: `soul_dek` (one live DEK per scope), `credential`, `credential_lease`, `browser_profile`; no cross-table foreign keys beyond the DEK links |
| `council/0001` | Council | this PR | Council (doc 10, WP3): `council_vote` (compare-and-set on version), `council_ballot`, `council_ballot_ver`, `council_transition`; reasoning is per-person encrypted |
| `council/0002` | Council high-impact | this PR | `council_vote.high_impact boolean NOT NULL DEFAULT false` (doc 10, Follow-up on dissent; doc 04). Own namespace, because `common/` is frozen |
| `council/0003` | Council membership handoff | this PR | `council_vote.membership_kind`, `membership_subject_id` (both or neither) and `membership_outcome_delivered_at` (doc 10, Membership handoff). Own namespace, because `common/` is frozen |
| `interrupts/0001` | INT1 follow-up | this PR | `interrupt_frame.reason` is replaced by sealed columns (`reason_sealed`, `reason_nonce`, `reason_key_id`); AES-256-GCM, bound to frame and agent ids. Lives in the `interrupts` namespace because `common/` is frozen |
| `0021` | EMAIL1 | this PR | Namespace `mail` (not `common`, which is frozen): mail core (doc 22 tables): `mail_domain`, `mail_mailbox`, `mail_message`, `mail_outbound`, `mail_blob`; personal bodies encrypted per person |
| `engines/0001` | WP2 | this PR | Engine registry, `engines` namespace (doc 20): `engine_projects`, `engine_grants` (default deny for write and exec; approval link is a TODO(component) to doc 15) |
| `gateway/0005` | Gateway | this PR | Gateway runtime grants (`gw_usage` append-only; `gw_provider`, `gw_model`, `gw_route`, `gw_quota_state`, `agent_model_policy` SELECT, INSERT, UPDATE). Lives in the `gateway` namespace (Bazaar.Server.Gateway assembly) because `common/` is frozen; no DELETE or TRUNCATE |
| `common/` | frozen | | No new files here. New SQL goes in its component namespace (`Data/Sql/<component_id>/`) |
| `kanban/0001` | KB-WP9 | this PR | `task_gate_decisions` (append-only council and owner gate decisions); adds `task.gate_recorded` and `task.review_approved` to the task event kinds |
| `kanban/0003` | KB-WD1 | this PR | `tasks.state` CHECK gains `withdrawn` (doc 12, "Withdrawn state", PROPOSED). `0002` is reserved for the import-job link (#1326) |
| `roadmap/0001` | RYU-WP12 | this PR | Objective roadmap views (doc 38, Layer 3): `roadmap_objectives`, `roadmap_phases`, `roadmap_progress`, `roadmap_phase_gate`; views only, no tables. Reads `vault_docs`, `tasks` and `task_links` (`vault_links` is not needed: `depends_on` comes from front matter) |
| `ryusei/0001` | WP-R3 | this PR | RyuseiFuda schedule (doc 38, Layer 2): `ryusei_trigger` (attach GC set exactly when `ping_mode = 'attach'`) and append-only `ryusei_fire` with `UNIQUE (trigger_id, scheduled_for)`; FKs to `tasks` and `gc` only |
| `company_memory/0001` | CM-WP5 | this PR | `decision_links`: derived decision chain edges from Vault decision records (doc 25 WP5); no foreign keys |
| `company_memory/0003` | CM-DROP | this PR | Drops the orphaned `decision_links` table of `0001`; the live index is `decision_link` (component `0002`, `Bazaar.Server.CompanyMemory.Postgres`) |
| `agent_turns/0001` | WP-TAINT | this PR | `session_taint`: append-only session taint snapshots, latest row per session, no-decrease trigger (doc 15); no foreign keys |
| `turns_inflight/0001` | WP-INFLIGHT | this PR | `in_flight_call`: crash markers for non-idempotent tool calls (doc 06; `PostgresInFlightCallStore`). Own namespace, because `turns` is the taint store's folder and `common/` is frozen; no foreign keys |
| `souls/0001` | SOUL-RET | this PR | `soul_retirement_step`: durable latest outcome per Soul, agent and step (doc 07, WP6). Lives in the `souls` namespace because `common/` is frozen; the file is embedded by `Bazaar.Server.Souls.Postgres` (`Sql/souls/`), not this project |
| `souls/0002` | SOUL-BIND | this PR | `soul_agent_binding`: append-only agent-to-Soul mapping (bound, rebound, retired), current row = highest seq; reached only through `ISoulBindings` in `Bazaar.Server.Souls`. No foreign keys (owner, 2026-11-16). The file is embedded by `Bazaar.Server.Souls.Postgres` (`Sql/souls/`) |
| `gc/0001` | GC-SOUL | this PR | `soul_id` and `soul_version` stamp columns on `gc_event` and `gc_message_version` (typed, indexed, set by the server from `ISoulBindings`, never from client input; agent events only); no foreign key to Souls, dangling stamps are found by the Souls reconciliation (doc 07, doc 01) |
| `gc/0003` | GC-WITHDRAW | this PR | `gc_message_version.withdrawn_by_import text` (PROPOSED, doc 01 Edits, doc 44 8.8): the import job id on a withdrawal version; null otherwise. Written only through `AppendRequest.WithdrawnByImport` |
| `gc/0005` | GC-TURN | this PR | `gc_message.turn_id uuid NULL` (doc 01, "Turn link on a message", PROPOSED): the agent turn that wrote the message, for the cost chip. Nullable, no backfill, no foreign key |
| `mentions/0001` | WP-HANDLES | this PR | `principal_handle`: optional unique lowercase handle per principal (agent or human id), the source of `@handle` mentions; backfills a slug of `agent.name` for existing agents. Lives in the `mentions` namespace because `common/` is frozen; no foreign keys |
| `modules/0001` | MM-WP-PERSIST (wave 2) | this PR | Module manager (doc 42): `module_update_decision` and `module_line_move_event`, both append-only with a refuse trigger; CHECK lists mirror the `UpdateDecision`, `LineMoveStep` and `LineMoveAuditKind` enums. Lives in the `modules` namespace because `common/` is frozen; no foreign keys |
| `modules/0002` | WP-INSTALL-GATE | this PR | `module_permission_approval`: owner-signed permission approvals, append-only with a refuse trigger; written with its `module.permissions.approved` audit row in one transaction (doc 48 section 1). Lives in the `modules` namespace; no foreign keys |
| `agent_safety/0001` | WP-BUDGET | this PR | `agent_token_spend`: per-agent token spend log behind `ITokenBudgetStore` (doc 15 quota table; `PostgresTokenBudgetStore`). Own namespace, because `common/` is frozen; no foreign keys |
| `agent_safety/0002` | WP-BUDGET-ATOMIC | this PR | Index `agent_token_spend (at)` for the cross-agent prune (`DELETE ... WHERE at <= $1`); the 0001 `(agent_id, at)` index cannot serve it |
| `skimmer/0001` | SKM-FAIL | this PR | `wake_decisions.path` also accepts `scorer_failed` (a scorer timeout, error or bad output, stored apart from a plain `default` defer; doc 13 "Failure"). Replaces the CHECK constraint only; own namespace, because `common/` is frozen |
| `skimmer/0002` | SKM-RET | this PR | `GRANT DELETE ON wake_decisions, gate_labels TO bazaar_app`, so the retention job (doc 13, Retention, PROPOSED) can delete derived rows; the GC log keeps no delete grant |
| `gc/0008` | GC-IDX | this PR | index `gc_message_version (gc_id, seq)` on the partitioned parent for stream reads (audit 2026-11-30, scaling); a read-side prefilter that uses it is a separate change |
| `gc/0009` | GC-ARCH-GUARD | this PR | trigger `gc_archived_at_guard` on `gc` (doc 01 archiving, PROPOSED; audit 2026-11-30): `archived_at` can be cleared only when the transaction-local setting `bazaar.allow_unarchive` is `on` (set by `GcLogWriter` around the unarchive UPDATE only), and a non-null stamp never changes to another value. Fails closed; idempotent. Archiving (NULL to a value) is untouched |
| `gc/0011` | APPROVAL-CHAT | this PR | `entry_ref.ref_kind` accepts `approval` (doc 01, PROPOSED) |
| `approval/0002` | APPROVAL-CHAT | this PR | `approval.gc_id`, `approval.note`, status `revoked` (doc 15 "Chat lines, note and revoke", PROPOSED) |
| `notifications/0001` | NOTIF-PG (doc 94, PROPOSED) | this PR | `notification_receipt`: delivery receipts of the channel registry, keyed `(channel, key)`, state `in_flight` or `done`. Lives in `Bazaar.Server.Notifications.Postgres` under `Sql/components/notifications`. No foreign keys |
| `device_enrolment/0001` | ENROL-PG | this PR | Owner device enrolment (doc 32 section 5b, PROPOSED): `enrolment_challenge`, `enrolment_code` (hash only), `biometric_credential`. Lives in `Bazaar.Server.DeviceEnrolment.Postgres` under `Sql/components/device_enrolment`, not in Bazaar.Server; needs `remote` first (`human`, `device`, `approval_key`). Foreign keys to `human` and `device` only |
| `agent_safety/0003` | KS-PERSIST | this PR | `kill_switch_global` (single row), `kill_switch_agent_stop`, `agent_containment`: the kill switch and containment state, reloaded on start (`PostgresKillSwitchStateStore`, `PostgresContainmentStateStore`). Own namespace, because `common/` is frozen; no foreign keys |
| `agent_safety/0004` | HOST-WIRING | this PR | `release_nonces`: pending owner release nonces, single-use via `DELETE ... RETURNING` (`PostgresNonceStore`), so a restart cannot replay a nonce. Own namespace; no foreign keys |
| `agent_safety/0005` | AUTO-CONTAIN | this PR | `auto_containment`: automatic containment records with undo window and state (doc 48 section 5.6; `PostgresContainmentRecordStore`). One in-force row per agent (partial unique index); `bazaar_app` gets SELECT, INSERT and UPDATE of `state` only. No foreign keys |
| `agent_safety/0006` | KS-DRILL | this PR | `drill_result`: append-only kill switch drill runs (`PostgresDrillResultStore`, `Bazaar.Server.AgentSafety.Drill`; doc 48 section 11). Runtime role has SELECT and INSERT only. Own namespace; no foreign keys |
| `identity/0001` | LEASE-DURABLE | this PR | `credential_lease.approval_id` with a unique partial index, so an approval backs at most one lease across restarts (`PostgresCredentialLeaseStore`). Own namespace, because `common/` is frozen |
| `constellation/0001` | WP-D (memory graph) | this PR | `constellation_memory_revision` and `constellation_memory_edge`: append-only memory graph revisions with one active revision per note (docs/design/constellation-memory-graph.md, "Store"). Owned by `ConstellationComponent`; the migration lives in the `constellation` namespace because `common/` is frozen; no foreign keys |
| `erasure/0001` | ERASE-HOLD | this PR | `legal_hold_event` (append-only, refuse trigger, `bazaar_app` insert and select only) and view `active_legal_hold`: legal holds (doc 48 section 9). Holds are created and released only through the owner's signed path, which is not on main yet. No foreign keys |
| `roles/0001` | ROLES | this PR | `role`, `role_grant`, `role_assignment`: custom roles with capability-over-scope grants and role assignments for human, agent and service principals (doc 48 section 4). Built-in templates are inserted by `RoleService`, not by SQL. No foreign keys to people or agents |
| `credential_broker/0001` | BROKER-PG (doc 48 section 10, PROPOSED) | this PR | `broker_agent_grant` (owner-approved grants, owner-class kind refused by CHECK, history kept), `broker_revocation` (append-only, refuse trigger), `broker_rotation_state`. Lives in `Bazaar.Server.CredentialBroker.Postgres` under `Sql/components/credential_broker`. No foreign keys |
| `0022+` | free | | Claim one by adding a row here in your PR, or ask the main session |
| `gateway/0002` | Claude Code CLI provider (doc 91 section 14, 6b) | this PR | Widens the `gw_provider.adapter` check (adds `claude_code_cli`) and the `gw_model` and `gw_usage` identity checks (adds `subscription`). No data changes. Applies in namespace `gateway` |

## Component namespaces

A component keeps its own migrations in `components/<name>/NNNN_name.sql`, numbered from `0001` in its own namespace. Those files do not share numbers with `common/`. Component tables have no cross-table foreign keys to `common/` tables. VM1 is the first: `components/vms/0001_vm_environment.sql` (`golden_image`, `environment_vm`, `environment_checkpoint`, `scoped_mount`, `exec_log`; doc 16). `components/offline_sync/0001_offline_sync.sql` is the offline sync module's (doc 56), embedded in `Bazaar.Server.OfflineSync.Postgres`.

## Claiming a number

1. Take the lowest free number and add your row (owner, work package, one-line content) to this table in the same PR as the migration.
2. If two PRs claim the same number, the one merged second renumbers before merging; the table is the tie-breaker.
3. Gaps are harmless: a late file below the highest applied number still runs, in numeric order. The runner still refuses duplicate versions and edited applied files.

Source: `docs/implementation-plan.md` and the development plan section 4.
| `audit/0003` | AUDIT-TABULA | this PR | `audit_log.on_behalf_of` and `audit_log.hash_format` (1 = pre-Tabula encoding, kept verifiable by `LegacyAuditChain`; 2 = Cdax.Tabula on chain `bazaar.audit`). Existing rows are not rewritten (doc 48 section 5.5a) |
